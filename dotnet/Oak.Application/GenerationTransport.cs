using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class GenerationClient
{
    /// <summary>Traverse the configured response selector one component at a time.</summary>
    private static string ReadField(JsonNode? node, string selector)
    {
        foreach (string key in selector.Split('.'))
            node = node switch
            {
                JsonObject obj => obj[key],
                JsonArray list when int.TryParse(key, out int i) && i >= 0 && i < list.Count => list[i],
                _ => null
            };
        // Some model hosts return a list even when only one output was requested.
        if (node is JsonArray { Count: > 0 } outputs) node = outputs[0];
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out string? text) && !string.IsNullOrWhiteSpace(text)) return text;
            if (value.TryGetValue<long>(out var number)) return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        throw new InvalidDataException("Missing generation response field");
    }

    /// <summary>Submit the expanded payload and poll when required before retrieving the result.</summary>
    private async Task<byte[]> AdaptAsync(GenerationProfile p, GenerationRequest r,
        GenerationAdapter adapter, CancellationToken cancel)
    {
        string? id = null;
        // Map placeholders to typed request values.
        JsonNode? Resolve(string token) => token switch
        {
            "{{prompt}}" => r.Prompt,
            "{{model}}" => p.Model,
            "{{seconds}}" => r.Seconds,
            "{{width}}" => r.Width,
            "{{height}}" => r.Height,
            "{{ratio}}" => VideoAspectRatio(r.Width, r.Height),
            "{{reference}}" => r.Reference == null ? null : DataUrl(r.Reference),
            "{{base64}}" => r.Reference == null ? null : Convert.ToBase64String(r.Reference),
            "{{id}}" => id,
            _ => throw new InvalidDataException("Unknown adapter placeholder")
        };

        // Send one adapter request with its configured headers.
        async Task<byte[]> Call(string route, JsonObject? body)
        {
            using var request = Request(p with { ApiKey = "" }, body == null ? HttpMethod.Get : HttpMethod.Post, route);
            foreach (var (key, value) in adapter.Headers) request.Headers.Add(key, value);
            if (adapter.Auth != "none" && p.ApiKey.Length > 0)
                request.Headers.Add(adapter.Auth == "bearer" ? "Authorization" : adapter.Auth, adapter.Prefix + p.ApiKey);
            if (body != null) request.Content = Json(GenerationAdapter.Expand(body, Resolve)!.AsObject());
            return await Fetch(request, (adapter.Format == "binary" ? 256 : 48) << 20, cancel).ConfigureAwait(false);
        }

        var bytes = await Call(adapter.Path, adapter.Body).ConfigureAwait(false);
        if (adapter.Format == "binary") return bytes;
        var response = JsonNode.Parse(bytes);
        if (adapter.Poll is { } poll)
        {
            id = VideoRouteSegment(ReadField(response, poll.Id), allowDot: true);
            string route = poll.Path.Replace("{{id}}", id);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (timer.Elapsed >= TimeSpan.FromMinutes(30)) throw new TimeoutException("Generation timed out");
                response = JsonNode.Parse(await Call(route, poll.Body).ConfigureAwait(false));
                string status = ReadField(response, poll.Status);
                if (poll.Success.Contains(status)) break;
                if (poll.Failure.Contains(status)) throw new InvalidDataException("Generation failed");
                await Task.Delay(TimeSpan.FromSeconds(poll.Interval), cancel).ConfigureAwait(false);
            }
        }

        string output = ReadField(response, adapter.Result);
        if (adapter.Format == "url") return await DownloadAsync(output, cancel).ConfigureAwait(false);
        if (output.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = output.IndexOf(',');
            if (comma < 0 || !output[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid generation data URI");
            output = output[(comma + 1)..];
        }
        try { return Convert.FromBase64String(output); }
        catch (FormatException) { throw new InvalidDataException("Invalid base64 media"); }
    }
}
