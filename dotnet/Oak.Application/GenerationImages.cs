using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class GenerationClient
{
    /// <summary>Choose an image protocol for the current profile.</summary>
    private async Task<byte[]> ImageAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        string provider = (p.Provider ?? "").Trim().ToLowerInvariant();
        return provider switch
        {
            "openai" => await OpenAiImageAsync(p, r, cancel).ConfigureAwait(false),
            "aliyun" => await AliyunImageAsync(p, r, cancel).ConfigureAwait(false),
            "siliconflow" => await SiliconFlowImageAsync(p, r, cancel).ConfigureAwait(false),
            "gemini" => await GeminiImageAsync(p, r, cancel).ConfigureAwait(false),
            _ => throw new NotSupportedException("Unsupported image provider")
        };
    }

    /// <summary>Use multipart editing for reference images and JSON for prompt-only requests.</summary>
    private async Task<byte[]> OpenAiImageAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        JsonObject response;
        if (r.Reference is { Length: > 0 } reference)
        {
            using var form = ImageEditForm(p, r, reference);
            response = await SendAsync(p, HttpMethod.Post, "images/edits", form, cancel).ConfigureAwait(false);
        }
        else
        {
            var body = ImageBody(p, r);
            response = await SendAsync(p, HttpMethod.Post, "images/generations", Json(body), cancel).ConfigureAwait(false);
        }
        return await ImageFromResponseAsync(response, cancel).ConfigureAwait(false);
    }

    // Qwen caps total pixel count, not each edge. Share the fitted size with
    // the approval dialog so the user sees exactly what will be submitted.
    /// <summary>Fit the output to provider constraints while preserving aspect ratio.</summary>
    public static GenerationRequest OutputSize(GenerationProfile profile, GenerationRequest request)
    {
        if (request.Video || profile.Provider != "aliyun" ||
            !profile.Model.StartsWith("qwen-image-3.0", StringComparison.OrdinalIgnoreCase) ||
            request.Width <= 0 || request.Height <= 0) return request;
        long pixels = (long)request.Width * request.Height;
        if (pixels is >= 262144 and <= 4194304) return request;
        bool enlarge = pixels < 262144;
        double factor = (enlarge ? 512 : 2048) / Math.Sqrt(pixels);
        // Round each edge toward the permitted side of the size limit.
        int Fit(int edge) => (int)(enlarge ? Math.Ceiling(edge * factor) : Math.Floor(edge * factor));
        return request with { Width = Fit(request.Width), Height = Fit(request.Height) };
    }

    /// <summary>Submit an image request through the configured Aliyun route.</summary>
    private async Task<byte[]> AliyunImageAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        r = OutputSize(p, r);
        // Select one route before submitting. Keep third-party gateways on their
        // configured protocol and never retry a potentially billable request.
        var endpoint = new Uri(p.BaseUrl);
        string root = p.BaseUrl.TrimEnd('/');
        bool official = endpoint.Host is "dashscope.aliyuncs.com" or "dashscope-intl.aliyuncs.com" or "dashscope-us.aliyuncs.com" ||
            endpoint.Host.EndsWith(".maas.aliyuncs.com", StringComparison.OrdinalIgnoreCase);
        if (official && endpoint.AbsolutePath.TrimEnd('/') == "/compatible-mode/v1")
            root = endpoint.GetLeftPart(UriPartial.Authority) + "/api/v1";
        if (root.EndsWith("/api/v1", StringComparison.Ordinal))
            return await AliyunNativeImageAsync(p with { BaseUrl = root }, r, cancel);
        var body = ImageBody(p, r);
        // Inline results avoid a second connection to a temporary signed CDN URL.
        if (p.Model.StartsWith("qwen-image-3.0", StringComparison.OrdinalIgnoreCase))
            body["response_format"] = "b64_json";
        if (r.Reference is { Length: > 0 } reference)
            body["image"] = DataUrl(reference);
        var response = await SendAsync(p, HttpMethod.Post, "images/generations", Json(body), cancel).ConfigureAwait(false);
        return await ImageFromResponseAsync(response, cancel).ConfigureAwait(false);
    }

    /// <summary>Encode image inputs in Aliyun’s native schema.</summary>
    private async Task<byte[]> AliyunNativeImageAsync(GenerationProfile profile, GenerationRequest request, CancellationToken cancel)
    {
        var content = new JsonArray();
        if (request.Reference is { Length: > 0 } reference)
            content.Add((JsonNode)new JsonObject { ["image"] = DataUrl(reference) });
        content.Add((JsonNode)new JsonObject { ["text"] = request.Prompt });
        var body = new JsonObject
        {
            ["model"] = profile.Model,
            ["input"] = new JsonObject
            {
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content })
            },
            ["parameters"] = new JsonObject { ["size"] = $"{request.Width}*{request.Height}", ["n"] = 1 }
        };
        bool wan = profile.Model.StartsWith("wan2.6-", StringComparison.OrdinalIgnoreCase);
        string route = wan ? "services/aigc/image-generation/generation" : "services/aigc/multimodal-generation/generation";
        var result = await SendAsync(profile, HttpMethod.Post, route,
            Json(body), cancel).ConfigureAwait(false);
        if (result["output"]?["choices"] is JsonArray { Count: > 0 } choices &&
            choices[0]?["message"]?["content"] is JsonArray parts)
            foreach (var part in parts)
                if (part is JsonObject obj && Text(obj, "image") is { } url)
                    return await DownloadImageAsync(url, cancel).ConfigureAwait(false);
        throw new InvalidDataException("DashScope returned no image");
    }

    /// <summary>Request a SiliconFlow image and resolve the returned media.</summary>
    private async Task<byte[]> SiliconFlowImageAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["model"] = p.Model,
            ["prompt"] = r.Prompt,
            ["image_size"] = $"{r.Width}x{r.Height}",
        };
        if (r.Reference is { Length: > 0 } reference)
        {
            body["images"] = new JsonArray(new JsonObject
            {
                ["url"] = DataUrl(reference)
            });
        }
        var response = await SendAsync(p, HttpMethod.Post, "images/generations", Json(body), cancel).ConfigureAwait(false);
        return await ImageFromResponseAsync(response, cancel).ConfigureAwait(false);
    }

    /// <summary>Select the Gemini image protocol for this model.</summary>
    private async Task<byte[]> GeminiImageAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel) =>
        await GeminiNativeImageAsync(p, r, r.Reference, cancel).ConfigureAwait(false);

    /// <summary>Read inline image data from native Gemini output.</summary>
    private async Task<byte[]> GeminiNativeImageAsync(GenerationProfile p, GenerationRequest r, byte[]? reference,
        CancellationToken cancel)
    {
        string root = (p.BaseUrl ?? "").Trim().TrimEnd('/');
        if (root.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
            root = root[..^"/openai".Length];
        var native = p with { BaseUrl = root };
        string model = (p.Model ?? "").Trim();
        if (model.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            model = model["models/".Length..];
        string route = $"models/{Uri.EscapeDataString(model)}";

        // Choose the closest aspect ratio supported by this model family.
        static string AspectRatio(int width, int height, bool imagen)
        {
            var candidates = imagen
                ? new (double Value, string Name)[]
                    { (1, "1:1"), (4d / 3, "4:3"), (3d / 4, "3:4"), (16d / 9, "16:9"), (9d / 16, "9:16") }
                : new (double Value, string Name)[]
                {
                    (1, "1:1"), (4d / 3, "4:3"), (3d / 4, "3:4"), (16d / 9, "16:9"), (9d / 16, "9:16"),
                    (3d / 2, "3:2"), (2d / 3, "2:3"), (5d / 4, "5:4"), (4d / 5, "4:5"), (21d / 9, "21:9")
                };
            double target = (double)width / height;
            string best = candidates[0].Name;
            double difference = double.MaxValue;
            foreach (var candidate in candidates)
            {
                double current = Math.Abs(candidate.Value - target);
                if (current >= difference) continue;
                difference = current;
                best = candidate.Name;
            }
            return best;
        }

        if (model.StartsWith("imagen", StringComparison.OrdinalIgnoreCase))
        {
            if (reference is { Length: > 0 })
                throw new NotSupportedException("Imagen does not support reference images");
            var body = new JsonObject
            {
                ["instances"] = new JsonArray(new JsonObject { ["prompt"] = r.Prompt }),
                ["parameters"] = new JsonObject
                {
                    ["sampleCount"] = 1,
                    ["aspectRatio"] = AspectRatio(r.Width, r.Height, true)
                }
            };
            var response = await SendAsync(native, HttpMethod.Post, route + ":predict", Json(body), cancel)
                .ConfigureAwait(false);
            if (response["predictions"] is JsonArray predictions)
                foreach (var prediction in predictions)
                    if (prediction is JsonObject item && Text(item, "bytesBase64Encoded") is { } encoded &&
                        TryDecodeBase64(encoded, out var bytes))
                        return bytes;
            throw new InvalidDataException("Image response contained no image data");
        }

        var parts = new JsonArray(new JsonObject { ["text"] = r.Prompt });
        if (reference is { Length: > 0 })
            parts.Add((JsonNode)new JsonObject
            {
                ["inlineData"] = new JsonObject
                {
                    ["mimeType"] = ImageMime(reference),
                    ["data"] = Convert.ToBase64String(reference)
                }
            });
        var nativeBody = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = parts
            }),
            ["generationConfig"] = new JsonObject
            {
                ["responseModalities"] = new JsonArray(
                    JsonValue.Create("TEXT"),
                    JsonValue.Create("IMAGE")),
                ["imageConfig"] = new JsonObject
                {
                    ["aspectRatio"] = AspectRatio(r.Width, r.Height, false)
                }
            }
        };
        var generated = await SendAsync(native, HttpMethod.Post, route + ":generateContent", Json(nativeBody), cancel)
            .ConfigureAwait(false);
        return await ImageFromResponseAsync(generated, cancel).ConfigureAwait(false);
    }

    /// <summary>Build the prompt-only JSON body.</summary>
    private static JsonObject ImageBody(GenerationProfile p, GenerationRequest r) => new()
    {
        ["model"] = p.Model,
        ["prompt"] = r.Prompt,
        ["size"] = $"{r.Width}x{r.Height}",
        ["n"] = 1
    };

    /// <summary>Attach reference bytes as a multipart file with the detected content type.</summary>
    private static MultipartFormDataContent ImageEditForm(GenerationProfile p, GenerationRequest r, byte[] reference)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(p.Model), "model");
        form.Add(new StringContent(r.Prompt), "prompt");
        form.Add(new StringContent($"{r.Width}x{r.Height}"), "size");
        form.Add(new StringContent("1"), "n");
        string mime = ImageMime(reference);
        var image = new ByteArrayContent(reference);
        image.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(image, "image", "reference" + ImageExtension(mime));
        return form;
    }

    /// <summary>Accept inline bytes or resolve a remote image location.</summary>
    private async Task<byte[]> ImageFromResponseAsync(JsonObject response, CancellationToken cancel)
    {
        if (response["data"] is JsonArray data && data.Count > 0 && data[0] is JsonObject item)
        {
            if (TryBase64(item, out var bytes)) return bytes;
            if (Url(item) is { } url) return await DownloadImageAsync(url, cancel).ConfigureAwait(false);
        }
        if (response["images"] is JsonArray images && images.Count > 0 && images[0] is JsonObject image)
        {
            if (Url(image) is { } url) return await DownloadImageAsync(url, cancel).ConfigureAwait(false);
            if (TryBase64(image, out var bytes)) return bytes;
        }
        if (response["candidates"] is JsonArray candidates)
        {
            foreach (var candidate in candidates)
            {
                if (candidate is not JsonObject candidateObject) continue;
                if (candidateObject["content"] is not JsonObject content) continue;
                if (content["parts"] is not JsonArray parts) continue;
                foreach (var part in parts)
                {
                    if (part is not JsonObject partObject) continue;
                    var inline = partObject["inlineData"] as JsonObject ?? partObject["inline_data"] as JsonObject;
                    if (inline == null) continue;
                    if (Text(inline, "data") is { } encoded && TryDecodeBase64(encoded, out var bytes))
                        return bytes;
                }
            }
        }
        throw new InvalidDataException("Image response contained no image data");
    }

    /// <summary>Fetch image bytes from the returned location.</summary>
    private async Task<byte[]> DownloadImageAsync(string url, CancellationToken cancel)
    {
        url = url.Trim();
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            if (TryDecodeBase64(url, out var bytes)) return bytes;
            throw new InvalidDataException("Image response contained invalid image data");
        }
        return await DownloadAsync(url, cancel).ConfigureAwait(false);
    }

    /// <summary>Look for supported inline image fields.</summary>
    private static bool TryBase64(JsonObject source, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        string? encoded = Text(source, "b64_json");
        return encoded != null && TryDecodeBase64(encoded, out bytes);
    }

    /// <summary>Reject malformed base64 before treating the result as media.</summary>
    private static bool TryDecodeBase64(string text, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        text = text.Trim();
        if (text.Length == 0) return false;
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = text.IndexOf(',');
            if (comma < 0) throw new InvalidDataException("Image response contained invalid image data");
            text = text[(comma + 1)..].Trim();
            if (text.Length == 0) throw new InvalidDataException("Image response contained invalid image data");
        }
        try { bytes = Convert.FromBase64String(text); }
        catch (FormatException)
        {
            throw new InvalidDataException("Image response contained invalid image data");
        }
        return bytes.Length > 0;
    }

    /// <summary>Extract a nonempty result URL.</summary>
    private static string? Url(JsonObject source) => Text(source, "url") is { Length: > 0 } url ? url : null;

    /// <summary>Read a string field without coercing arbitrary nodes.</summary>
    private static string? Text(JsonObject source, string name) =>
        source[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Encode an inline reference with its MIME type.</summary>
    private static string DataUrl(byte[] bytes) =>
        $"data:{ImageMime(bytes)};base64,{Convert.ToBase64String(bytes)}";

    /// <summary>Identify the image representation from its signature.</summary>
    private static string ImageMime(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "image/jpeg";
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
            data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A) return "image/png";
        if (data.Length >= 6 && data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46 &&
            data[3] == 0x38) return "image/gif";
        if (data.Length >= 12 && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
            data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50) return "image/webp";
        return "image/png";
    }

    /// <summary>Match the upload filename suffix to its content type.</summary>
    private static string ImageExtension(string mime) => mime switch
    {
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        _ => ".png"
    };
}
