using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    // Local navigation request. A read-only bin preview must never consume it.
    public string? RequestedComposition { get; private set; }
    public void AcknowledgeComposition() => RequestedComposition = null;

    // Never compare encoded media slots: the two snapshots can order them differently.
    public static JsonObject MergeCompositions(JsonObject before, JsonObject local,
        JsonObject remote, out Dictionary<string,string> recovered)
    {
        recovered = [];
        var merged = remote.DeepClone().AsObject();
        var scenes = merged["Scenes"]!.AsArray();
        static Dictionary<string,JsonNode> Index(JsonObject data) =>
            data["Scenes"]!.AsArray().ToDictionary(s=>s!["Id"]!.GetValue<string>(),s=>s!);
        // Linked snapshots are derived. A child edit must not manufacture
        // conflicts in all of its ancestors.
        static JsonNode? Authored(JsonNode? scene)
        {
            if (scene?["Document"]?["root"] is not {} root || !CompositionReferences.Links(root).Any())
                return scene;
            var result = scene.DeepClone();
            foreach (var layer in CompositionReferences.Links(result["Document"]!["root"]!))
                layer["source"]!.AsObject().Remove("comp");
            return result;
        }
        var original = Index(before);
        var incoming = Index(local);
        var current = Index(merged);
        foreach (var (id,scene) in incoming)
        {
            original.TryGetValue(id,out var prior);
            current.TryGetValue(id,out var live);
            var authored = Authored(scene);
            var previous = Authored(prior);
            if (JsonNode.DeepEquals(authored,previous)) continue;
            var published = Authored(live);
            if (JsonNode.DeepEquals(authored,published)) continue;
            var copy = scene.DeepClone();
            if (!JsonNode.DeepEquals(previous,published))
            {
                // Preserve references to the published version. The author can inspect
                // their local variant without overwriting another editor's work.
                var replacement = Guid.NewGuid().ToString("N");
                recovered[id] = replacement;
                copy["Id"] = replacement;
                copy["Name"] = scene["Name"]!.ToString() + " (local copy)";
                if (merged["SceneFolders"]?[id] is {} folder)
                    merged["SceneFolders"]![replacement] = folder.DeepClone();
                scenes.Add(copy);
            }
            else if (live == null) scenes.Add(copy);
            else scenes[scenes.IndexOf(live)] = copy;
        }
        if (scenes.Count is 0 or > 4096 || original.Keys.Except(incoming.Keys).Any())
            throw new InvalidOperationException("Cannot merge composition list changes");
        foreach (var (key,value) in local["Media"]!.AsObject())
        {
            var prior = before["Media"]?[key];
            var live = merged["Media"]![key];
            if (JsonNode.DeepEquals(value,live)) continue;
            if (JsonNode.DeepEquals(value,prior) && live != null) continue;
            if (live != null && !JsonNode.DeepEquals(prior,live))
                throw new InvalidOperationException("Conflicting media relink: " + key);
            merged["Media"]![key] = value?.DeepClone();
        }
        if (!JsonNode.DeepEquals(local["Report"],before["Report"]))
            merged["Report"] = local["Report"]?.DeepClone();
        CompositionReferences.Refresh(scenes);
        return merged;
    }
}
