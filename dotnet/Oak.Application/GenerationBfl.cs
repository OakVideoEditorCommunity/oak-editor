using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class GenerationClient
{
    /// <summary>Follow the Black Forest Labs submission and result protocol.</summary>
    private async Task<byte[]> BflAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        if (r.Video) throw new ArgumentException("BFL supports image generation only");
        p = p with
        {
            BaseUrl = string.IsNullOrWhiteSpace(p.BaseUrl) ? "https://api.bfl.ai/v1" : p.BaseUrl.Trim(),
            Model = string.IsNullOrWhiteSpace(p.Model) ? "flux-2-pro" : p.Model.Trim()
        };
        if (p.Model is "." or ".." || p.Model.Length > 256 || p.Model.Any(c =>
            !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_' && c != '.'))
            throw new ArgumentException("Invalid BFL model");
        var root = new Uri(p.BaseUrl.TrimEnd('/') + "/");
        var body = new JsonObject
        {
            ["prompt"] = r.Prompt,
            ["width"] = r.Width,
            ["height"] = r.Height,
            ["output_format"] = "png"
        };
        if (r.Reference is { Length: > 0 } reference)
            body["input_image"] = Convert.ToBase64String(reference);
        var queued = await SendAsync(p, HttpMethod.Post, p.Model, Json(body), cancel).ConfigureAwait(false);
        string polling = Text(queued, "polling_url") ?? throw new InvalidDataException("Invalid BFL response");
        if (!Uri.TryCreate(polling, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0) throw new InvalidDataException("Invalid BFL polling URL");

        var pollingProfile = p;
        string route;
        if (root.IsBaseOf(uri) && root.Scheme == uri.Scheme && root.Authority == uri.Authority)
        {
            route = root.MakeRelativeUri(uri).ToString();
        }
        else if (root.Scheme == "https" && root.Host == "api.bfl.ai" && root.IsDefaultPort &&
            root.AbsolutePath == "/v1/" && uri.Scheme == "https" && uri.IsDefaultPort &&
            uri.AbsolutePath == "/v1/get_result" && uri.Host.StartsWith("api.", StringComparison.OrdinalIgnoreCase) &&
            uri.Host.EndsWith(".bfl.ai", StringComparison.OrdinalIgnoreCase) &&
            uri.Host.Length > "api..bfl.ai".Length)
        {
            pollingProfile = p with { BaseUrl = $"https://{uri.Host}/v1" };
            route = "get_result" + uri.Query;
        }
        else throw new InvalidDataException("Untrusted BFL polling URL");

        for (int attempt = 0; attempt < 600; attempt++)
        {
            var response = await SendAsync(pollingProfile, HttpMethod.Get, route, null, cancel).ConfigureAwait(false);
            string status = Text(response, "status")?.Trim() ??
                throw new InvalidDataException("Invalid BFL status response");
            if (status.Equals("Ready", StringComparison.OrdinalIgnoreCase))
            {
                var result = response["result"] as JsonObject;
                string sample = Text(result ?? new JsonObject(), "sample") ??
                    throw new InvalidDataException("BFL response contained no image");
                return await DownloadAsync(sample, cancel).ConfigureAwait(false);
            }
            if (!status.Equals("Pending", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("BFL image generation failed");
            await Task.Delay(1000, cancel).ConfigureAwait(false);
        }
        throw new TimeoutException("BFL image generation timed out");
    }
}
