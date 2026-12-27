using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class GenerationClient
{
    // Gemini Omni uses Interactions. The SDK-only output_video property
    // isn't present on the wire. Ignore echoed inputs and intermediate steps.
    /// <summary>Handle Omni output according to the requested duration.</summary>
    private async Task<byte[]> OmniAsync(GenerationProfile p, GenerationRequest r, CancellationToken cancel)
    {
        if (r.Seconds is < 3 or > 15) throw new ArgumentOutOfRangeException(nameof(r.Seconds));
        var inputs = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = r.Prompt });
        if (r.Reference != null)
            inputs.Add((JsonNode)new JsonObject { ["type"] = "image", ["mime_type"] = "image/png",
                ["data"] = Convert.ToBase64String(r.Reference) });
        var body = new JsonObject
        {
            ["model"] = p.Model, ["input"] = inputs,
            ["response_format"] = new JsonObject
            {
                ["type"] = "video", ["duration"] = $"{r.Seconds}s",
                ["aspect_ratio"] = r.Width < r.Height ? "9:16" : "16:9"
            }
        };
        var result = await SendAsync(p, HttpMethod.Post, "interactions", Json(body), cancel).ConfigureAwait(false);
        if (result["status"]?.GetValue<string>() == "completed" && result["steps"] is JsonArray steps)
            foreach (var step in steps.OfType<JsonObject>())
                if (step["type"]?.GetValue<string>() == "model_output" && step["content"] is JsonArray parts)
                    foreach (var part in parts.OfType<JsonObject>())
                        if (part["type"]?.GetValue<string>() == "video" && part["data"]?.GetValue<string>() is string data)
                            return Convert.FromBase64String(data);
        throw new InvalidDataException("No generated video");
    }
}
