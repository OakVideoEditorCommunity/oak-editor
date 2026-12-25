using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class Assistant
{
    private const int PreviewLimit = 10;

    // Keep one provider call id per batch. The original contract still
    // describes each element and single calls stay wire compatible.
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
            if (function["name"]!.GetValue<string>() == "preview_frame") batch["maxItems"] = PreviewLimit;
            schema.Remove("required");
            schema["properties"]!["batch"] = batch;
        }
    }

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
