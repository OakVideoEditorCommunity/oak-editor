using System.Text.Json.Nodes;

namespace Oak.Application;

// comp_ref identifies the editable resource. The embedded comp is the render
// snapshot consumed by standalone workers, including audio and offline exports.
public static class CompositionReferences
{
    public static IEnumerable<JsonObject> Links(JsonNode root)
    {
        if (root["layers"] is not JsonArray layers) yield break;
        foreach (var layer in layers.OfType<JsonObject>())
        {
            if (layer["comp_ref"] != null) yield return layer;
            else if (layer["source"] is JsonObject source && source["comp"] is {} child)
                foreach (var link in Links(child)) yield return link;
        }
    }

    public static Dictionary<string,JsonObject> Resolve(Dictionary<string,JsonObject> docs)
    {
        var result = new Dictionary<string,JsonObject>();
        var visiting = new HashSet<string>();
        long remaining = 64L << 20;
        JsonObject Visit(string id, int depth)
        {
            if (depth > 16 || !docs.TryGetValue(id,out var doc))
                throw new InvalidDataException("Missing or excessively nested composition " + id);
            if (result.TryGetValue(id,out var ready)) return ready;
            if (!visiting.Add(id)) throw new InvalidDataException("Circular composition reference " + id);
            var copy = doc;
            if (doc["root"] is {} root && Links(root).Any())
            {
                copy = doc.DeepClone().AsObject();
                foreach (var layer in Links(copy["root"]!))
                {
                    var child = Visit(layer["comp_ref"]!.GetValue<string>(),depth+1)["root"]!;
                    if ((remaining -= child.ToJsonString().Length) < 0)
                        throw new InvalidDataException("Composition reference expansion too large");
                    layer["source"]!["comp"] = child.DeepClone();
                }
                if (JsonNode.DeepEquals(doc,copy)) copy = doc;
            }
            visiting.Remove(id);
            return result[id] = copy;
        }
        foreach (var id in docs.Keys) Visit(id,0);
        return result;
    }

    internal static void Refresh(JsonArray scenes)
    {
        var docs = scenes.OfType<JsonObject>().Where(s=>s["Id"] != null && s["Document"] is JsonObject)
            .ToDictionary(s=>s["Id"]!.ToString(),s=>s["Document"]!.AsObject());
        var resolved = Resolve(docs);
        foreach (var (key,value) in resolved)
            if (value != docs[key]) docs[key].Parent!["Document"] = value;
    }
}
