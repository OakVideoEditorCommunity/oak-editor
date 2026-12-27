using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class Assistant
{
    private readonly int requestBudget = AiSettings.DefaultRequestMiB * 1024 * 1024;
    // Payload() already limits text and schemas to 512 KiB. Reserve their space before capturing images.
    private int ImageAllowance => requestBudget - 512 * 1024;
    private readonly int frameLimit = AiSettings.DefaultFrames;
    private readonly int toolLimit;

    /// <summary>Count prior images as well as new samples against the provider request limit.</summary>
    private void TrimImages(JsonArray messages, ref int imageBytes)
    {
        var images = new Queue<JsonObject>();
        foreach (var message in messages)
        {
            if (message?["content"] is not JsonArray parts) continue;
            foreach (var part in parts)
            {
                if (part?["image_url"] == null) continue;
                images.Enqueue(part.AsObject());
                if (images.Count <= frameLimit) continue;
                var oldest = images.Dequeue();
                imageBytes -= oldest["image_url"]!["url"]!.GetValue<string>().Length;
                oldest.Clear();
                oldest["type"] = "text";
                oldest["text"] = "Older image omitted. Request it again if needed.";
            }
        }
    }

    /// <summary>Keep the advertised maximum consistent with the per-round execution budget.</summary>
    private void ApplyBatchLimits(JsonArray tools)
    {
        foreach (var tool in tools)
        {
            var function = tool!["function"]!;
            int limit = (string?)function["name"] == "preview_frame" ? frameLimit : toolLimit;
            if (limit > 0) function["parameters"]!["properties"]!["batch"]!["maxItems"] = limit;
        }
    }

    // Keep one provider call id per batch. The original contract still
    // describes each element and single calls stay wire compatible.
    /// <summary>Extend individual tool schemas with a batch form while retaining single-call
    /// compatibility.</summary>
    private static void EnableBatches(JsonArray tools)
    {
        foreach (var tool in tools)
        {
            var function = tool!["function"]!;
            var schema = function["parameters"]!.AsObject();
            var batch = new JsonObject
            {
                ["type"] = "array", ["minItems"] = 1, ["items"] = schema.DeepClone(),
                ["description"] = "Instead of single arguments, supply only batch. Items run in order. Stop on failure."
            };
            schema.Remove("required");
            schema["properties"]!["batch"] = batch;
        }
    }

    /// <summary>Summarize individual outcomes against the requested batch size.</summary>
    private static string BatchReceipt(List<string> results, int total)
    {
        var items = new JsonArray();
        foreach (var result in results)
        {
            try { items.Add(JsonNode.Parse(result)); }
            catch (JsonException) { items.Add((JsonNode)result); }
        }
        return new JsonObject { ["results"] = items, ["skipped"] = total - results.Count }.ToJsonString(WireJson);
    }
}
