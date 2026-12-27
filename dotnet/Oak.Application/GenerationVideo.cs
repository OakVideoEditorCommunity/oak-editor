using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class GenerationClient
{
    private const int VideoPollLimit = 900;

    /// <summary>Select the provider’s video protocol.</summary>
    private async Task<byte[]> VideoAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        return (p.Provider ?? "").Trim().ToLowerInvariant() switch
        {
            "openai" => await OpenAiVideoAsync(p, r, cancel).ConfigureAwait(false),
            "aliyun" => await AliyunVideoAsync(p, r, cancel).ConfigureAwait(false),
            "siliconflow" => await SiliconFlowVideoAsync(p, r, cancel).ConfigureAwait(false),
            "gemini" => await GeminiVideoAsync(p, r, cancel).ConfigureAwait(false),
            _ => throw new NotSupportedException("Unsupported video provider")
        };
    }

    /// <summary>Submit the OpenAI job and retrieve its completed content.</summary>
    private async Task<byte[]> OpenAiVideoAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(p.Model), "model");
        form.Add(new StringContent(r.Prompt), "prompt");
        form.Add(new StringContent($"{r.Width}x{r.Height}"), "size");
        form.Add(new StringContent(r.Seconds.ToString()), "seconds");
        if (r.Reference is { Length: > 0 } reference)
        {
            var image = new ByteArrayContent(reference);
            image.Headers.ContentType = new MediaTypeHeaderValue(ImageMime(reference));
            form.Add(image, "input_reference", "reference" + ImageExtension(ImageMime(reference)));
        }
        var response = await SendAsync(p, HttpMethod.Post, "videos", form, cancel).ConfigureAwait(false);
        string id = VideoRouteSegment(RequiredVideoText(response, "id"));
        for (int attempt = 0; attempt < VideoPollLimit; attempt++)
        {
            var status = await SendAsync(p, HttpMethod.Get, $"videos/{id}", null, cancel).ConfigureAwait(false);
            string state = RequiredVideoText(status, "status");
            if (VideoSucceeded(state))
                return await ReadAsync(p, $"videos/{id}/content", cancel).ConfigureAwait(false);
            if (!VideoPending(state)) throw new InvalidDataException("Video generation failed");
            await VideoPollDelay(cancel).ConfigureAwait(false);
        }
        throw new TimeoutException("Video generation timed out");
    }

    /// <summary>Create an asynchronous Aliyun task and follow its status.</summary>
    private async Task<byte[]> AliyunVideoAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        var input = new JsonObject { ["prompt"] = r.Prompt };
        if (r.Reference is { Length: > 0 } reference) input["img_url"] = DataUrl(reference);
        var body = new JsonObject
        {
            ["model"] = p.Model,
            ["input"] = input,
            ["parameters"] = new JsonObject
            {
                ["size"] = $"{r.Width}*{r.Height}",
                ["duration"] = r.Seconds
            }
        };
        if (r.Reference != null || p.Model.StartsWith("wan2.7", StringComparison.OrdinalIgnoreCase))
        {
            var parameters = body["parameters"]!.AsObject();
            parameters.Remove("size");
            parameters["resolution"] = Math.Min(r.Width, r.Height) >= 1080 ? "1080P" : "720P";
            if (r.Reference == null) parameters["ratio"] = VideoAspectRatio(r.Width, r.Height);
        }
        var response = await SendAsync(p, HttpMethod.Post,
            "services/aigc/video-generation/video-synthesis", Json(body), cancel).ConfigureAwait(false);
        var output = response["output"] as JsonObject ?? throw new InvalidDataException("Invalid video response");
        string id = VideoRouteSegment(RequiredVideoText(output, "task_id"));
        for (int attempt = 0; attempt < VideoPollLimit; attempt++)
        {
            var status = await SendAsync(p, HttpMethod.Get, $"tasks/{id}", null, cancel).ConfigureAwait(false);
            output = status["output"] as JsonObject ?? throw new InvalidDataException("Invalid video response");
            string state = RequiredVideoText(output, "task_status");
            if (VideoSucceeded(state))
                return await DownloadVideoAsync(p, RequiredVideoText(output, "video_url"), cancel).ConfigureAwait(false);
            if (!VideoPending(state)) throw new InvalidDataException("Video generation failed");
            await VideoPollDelay(cancel).ConfigureAwait(false);
        }
        throw new TimeoutException("Video generation timed out");
    }

    /// <summary>Poll the SiliconFlow job for its output.</summary>
    private async Task<byte[]> SiliconFlowVideoAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["model"] = p.Model,
            ["prompt"] = r.Prompt,
            ["ratio"] = VideoAspectRatio(r.Width, r.Height),
            ["resolution"] = Math.Min(r.Width, r.Height) <= 480 ? "480p" : "768p",
            ["duration"] = r.Seconds
        };
        if (r.Reference is { Length: > 0 } reference)
            body["images"] = new JsonArray(new JsonObject { ["url"] = DataUrl(reference), ["role"] = "first_frame" });
        var response = await SendAsync(p, HttpMethod.Post, "video/submit", Json(body), cancel).ConfigureAwait(false);
        string id = VideoRouteSegment(OptionalVideoText(response, "requestId") ??
            OptionalVideoText(response, "request_id") ?? throw new InvalidDataException("Invalid video response"));
        for (int attempt = 0; attempt < VideoPollLimit; attempt++)
        {
            var query = new JsonObject { ["requestId"] = id };
            var status = await SendAsync(p, HttpMethod.Post, "video/status", Json(query), cancel).ConfigureAwait(false);
            string state = RequiredVideoText(status, "status");
            if (VideoSucceeded(state))
            {
                string? url = VideoUrl(status["results"]?["videos"]) ?? VideoUrl(status["videos"]);
                if (url == null) throw new InvalidDataException("Invalid video response");
                return await DownloadVideoAsync(p, url, cancel).ConfigureAwait(false);
            }
            if (!VideoPending(state)) throw new InvalidDataException("Video generation failed");
            await VideoPollDelay(cancel).ConfigureAwait(false);
        }
        throw new TimeoutException("Video generation timed out");
    }

    /// <summary>Resolve a Gemini long-running operation to a video.</summary>
    private async Task<byte[]> GeminiVideoAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        string model = (p.Model ?? "").Trim();
        if (model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) model = model["models/".Length..];
        model = VideoRouteSegment(model, allowDot: true);
        var instance = new JsonObject { ["prompt"] = r.Prompt };
        if (r.Reference is { Length: > 0 } reference)
        {
            instance["image"] = new JsonObject
            {
                ["bytesBase64Encoded"] = Convert.ToBase64String(reference),
                ["mimeType"] = ImageMime(reference)
            };
        }
        var body = new JsonObject
        {
            ["instances"] = new JsonArray(instance),
            ["parameters"] = new JsonObject
            {
                ["aspectRatio"] = VideoAspectRatio(r.Width, r.Height),
                ["durationSeconds"] = r.Seconds
            }
        };
        var response = await SendAsync(p, HttpMethod.Post,
            $"models/{model}:predictLongRunning", Json(body), cancel).ConfigureAwait(false);
        string operation = VideoOperation(RequiredVideoText(response, "name"));
        for (int attempt = 0; attempt < VideoPollLimit; attempt++)
        {
            var status = await SendAsync(p, HttpMethod.Get, operation, null, cancel).ConfigureAwait(false);
            if (status["done"] is not JsonValue done || !done.TryGetValue<bool>(out bool complete))
                throw new InvalidDataException("Invalid video response");
            if (!complete)
            {
                await VideoPollDelay(cancel).ConfigureAwait(false);
                continue;
            }
            if (status["error"] != null) throw new InvalidDataException("Video generation failed");
            var result = status["response"] as JsonObject ?? throw new InvalidDataException("Invalid video response");
            var generated = result["generateVideoResponse"] as JsonObject ?? result;
            string? url = VideoUrl(generated["generatedSamples"]) ?? VideoUrl(generated["generatedVideos"]);
            if (url == null) throw new InvalidDataException("Invalid video response");
            return await DownloadVideoAsync(p, url, cancel).ConfigureAwait(false);
        }
        throw new TimeoutException("Video generation timed out");
    }

    /// <summary>Select the download route for provider or external media.</summary>
    private async Task<byte[]> DownloadVideoAsync(GenerationProfile p, string url, CancellationToken cancel)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0) throw new InvalidDataException("Invalid result URL");
        var root = new Uri(p.BaseUrl.TrimEnd('/') + "/");
        if (root.IsBaseOf(uri) && root.Scheme == uri.Scheme && root.Authority == uri.Authority)
        {
            string route = root.MakeRelativeUri(uri).ToString();
            if (route.Length == 0) throw new InvalidDataException("Invalid result URL");
            return await ReadAsync(p, route, cancel).ConfigureAwait(false);
        }
        return await DownloadAsync(uri.AbsoluteUri, cancel).ConfigureAwait(false);
    }

    /// <summary>Find a usable video location in the result list.</summary>
    private static string? VideoUrl(JsonNode? node)
    {
        if (node is not JsonArray videos) return null;
        foreach (var item in videos)
        {
            if (item is not JsonObject entry) continue;
            var video = entry["video"] as JsonObject ?? entry;
            string? url = OptionalVideoText(video, "uri") ?? OptionalVideoText(video, "url");
            if (!string.IsNullOrWhiteSpace(url)) return url;
        }
        return null;
    }

    /// <summary>Validate an operation name before polling.</summary>
    private static string VideoOperation(string name)
    {
        var parts = name.Trim().Split('/');
        if (parts.Length == 4 && parts[0] == "models" && parts[2] == "operations")
            return $"models/{VideoRouteSegment(parts[1], true)}/operations/{VideoRouteSegment(parts[3])}";
        if (parts.Length != 2 || parts[0] != "operations") throw new InvalidDataException("Invalid video operation");
        return "operations/" + VideoRouteSegment(parts[1]);
    }

    /// <summary>Restrict job IDs to a safe route segment.</summary>
    private static string VideoRouteSegment(string value, bool allowDot = false)
    {
        value = value.Trim();
        if (value.Length is 0 or > 256 || allowDot && value is "." or ".." ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-' && !(allowDot && c == '.')))
            throw new InvalidDataException("Invalid video identifier");
        return value;
    }

    /// <summary>Reject missing metadata required to continue polling.</summary>
    private static string RequiredVideoText(JsonObject source, string name) =>
        OptionalVideoText(source, name) ?? throw new InvalidDataException("Invalid video response");

    /// <summary>Read optional job metadata without assuming success.</summary>
    private static string? OptionalVideoText(JsonObject source, string name) =>
        source[name] is JsonValue value && value.TryGetValue<string>(out var text) &&
        !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    /// <summary>Recognize terminal success states across providers.</summary>
    private static bool VideoSucceeded(string status) => status.Trim().ToLowerInvariant() is
        "complete" or "completed" or "success" or "succeed" or "succeeded";

    /// <summary>Distinguish pending jobs from terminal failures.</summary>
    private static bool VideoPending(string status) => status.Trim().ToLowerInvariant() is
        "pending" or "queued" or "submitted" or "running" or "processing" or "in_progress";

    /// <summary>Wait between polls while remaining cancellable.</summary>
    private static Task VideoPollDelay(CancellationToken cancel) =>
        Task.Delay(TimeSpan.FromSeconds(2), cancel);

    /// <summary>Reduce the raster dimensions to an aspect ratio.</summary>
    private static string VideoAspectRatio(int width, int height)
    {
        int divisor = Gcd(width, height);
        return $"{width / divisor}:{height / divisor}";
    }

    /// <summary>Find the shared integer scale of both dimensions.</summary>
    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
