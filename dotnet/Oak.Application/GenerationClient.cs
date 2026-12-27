using System.Buffers;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed record GenerationRequest(bool Video, string Prompt, int Width, int Height, int Seconds, byte[]? Reference);

/// <summary>Provider traffic is independent of the chat service. Only the configured
/// API root receives credentials. Temporary media URLs are fetched anonymously.</summary>
public sealed partial class GenerationClient(HttpClient http)
{
    /// <summary>Dispatch by provider and requested media kind.</summary>
    public async Task<byte[]> GenerateAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(r.Prompt) || r.Prompt.Length > 4096 ||
            r.Width is < 64 or > 8192 || r.Height is < 64 or > 8192 ||
            r.Video && r.Seconds is < 1 or > 60 || r.Reference is { Length: > 16_777_216 })
            throw new ArgumentException("Invalid generation request");
        if (p.Provider == "custom") return await AdaptAsync(p, r, GenerationAdapter.Parse(p.Workflow), cancel).ConfigureAwait(false);
        if (p.Provider == "bfl" && !r.Video) return await BflAsync(p, r, cancel).ConfigureAwait(false);
        if (p.Provider is "runway" or "replicate" || p.Provider == "luma" && r.Video)
            return await AdaptAsync(p, r, GenerationAdapter.Preset(p, r), cancel).ConfigureAwait(false);
        if (p.Provider == "comfyui") return await ComfyAsync(p, r, cancel).ConfigureAwait(false);
        if (p.Provider is not ("openai" or "aliyun" or "siliconflow" or "gemini"))
            throw new ArgumentException("Unsupported provider");
        if (r.Video && p.Provider == "gemini" && p.Model.Contains("omni", StringComparison.OrdinalIgnoreCase))
            return await OmniAsync(p, r, cancel).ConfigureAwait(false);
        return r.Video ? await VideoAsync(p, r, cancel).ConfigureAwait(false)
                       : await ImageAsync(p, r, cancel).ConfigureAwait(false);
    }

    /// <summary>Encode provider JSON with an explicit UTF-8 content type.</summary>
    private static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    /// <summary>Bind authentication to the configured service route.</summary>
    private static HttpRequestMessage Request(GenerationProfile p, HttpMethod method, string route)
    {
        var root = new Uri(p.BaseUrl.TrimEnd('/') + "/");
        var uri = new Uri(root, route.TrimStart('/'));
        if (!(root.Scheme == "https" || root.Scheme == "http" && root.IsLoopback) ||
            root.UserInfo.Length != 0 || root.Query.Length != 0 || root.Fragment.Length != 0 ||
            !root.IsBaseOf(uri) || uri.Authority != root.Authority || uri.UserInfo.Length != 0)
            throw new InvalidDataException("Invalid generation endpoint");
        var request = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrEmpty(p.ApiKey))
        {
            if (p.Provider == "bfl") request.Headers.Add("x-key", p.ApiKey);
            else if (p.Provider == "gemini" && !root.AbsolutePath.EndsWith("/openai/", StringComparison.Ordinal))
                request.Headers.Add("x-goog-api-key", p.ApiKey);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.ApiKey);
        }
        if (p.Provider == "aliyun" && route.Contains("video-synthesis", StringComparison.Ordinal))
            request.Headers.Add("X-DashScope-Async", "enable");
        return request;
    }

    /// <summary>Require an object response for provider field extraction.</summary>
    private async Task<JsonObject> SendAsync(GenerationProfile profile, HttpMethod method, string route,
        HttpContent? content, CancellationToken cancel)
    {
        using var request = Request(profile, method, route);
        request.Content = content;
        var data = await Fetch(request, 48 << 20, cancel).ConfigureAwait(false);
        return JsonNode.Parse(data)?.AsObject() ?? throw new InvalidDataException("Empty response");
    }

    /// <summary>Retrieve an output URL separately from authenticated API requests.</summary>
    private async Task<byte[]> DownloadAsync(string url, CancellationToken cancel)
    {
        var uri = new Uri(url, UriKind.Absolute);
        if (uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.IsLoopback)
            throw new InvalidDataException("Invalid result URL");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        return await Fetch(request, 256 << 20, cancel).ConfigureAwait(false);
    }

    /// <summary>Fetch binary content through an authenticated provider route.</summary>
    private async Task<byte[]> ReadAsync(GenerationProfile p, string route, CancellationToken cancel)
    {
        using var request = Request(p, HttpMethod.Get, route);
        return await Fetch(request, 256 << 20, cancel).ConfigureAwait(false);
    }

    /// <summary>Enforce the body limit while reading and propagate cancellation.</summary>
    private async Task<byte[]> Fetch(HttpRequestMessage request, int max, CancellationToken cancel)
    {
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Generation HTTP error", null, response.StatusCode);
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("Result too large");
        await using var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int count;
            while ((count = await input.ReadAsync(buffer, cancel).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > max) throw new InvalidDataException("Result too large");
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
