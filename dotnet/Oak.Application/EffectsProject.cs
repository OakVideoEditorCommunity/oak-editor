using Quercus;
using System.Text;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public void PlaceComposition(Sequence sequence, long start, string id)
    {
        var scene = ReadEffects(EffectsSnapshot)["Scenes"]!.AsArray().Single(s => s!["Id"]?.GetValue<string>() == id)!;
        var duration = scene["Document"]!["root"]!["duration"]!;
        var seconds = new Rational(duration[0]!.GetValue<long>(), duration[1]!.GetValue<long>());
        var end = checked(start + FrameTime.Count(seconds, sequence.FrameRate));
        var name = scene["Name"]!.GetValue<string>();
        Change(() => session.PlaceComposition(sequence.Id, start, end, id, name));
    }

    public string? LinkedScene(EffectGraph graph)
    {
        var source = graph.Nodes.FirstOrDefault(n => n.Type == EditorSession.CompositionType && graph.Chain.Contains(n.Id));
        return source == null ? null : Parameters(graph, source.Id).Single(p => p.Id == "scene_id").Value;
    }

    public bool UsesScene(string id) => Sequences.Any(seq => Tracks(seq.Id)
        .Where(t => t.Media == TrackMedia.Video).SelectMany(t => t.Blocks)
        .Any(b => b.IsClip && LinkedScene(Graph(seq.Id, b.Id)) == id));

    public string EffectsSnapshot => session.EffectsSnapshot();

    // Only the reference table needs translation when the graph loader
    // assigns new node handles. Never interpret a path in a shared snapshot.
    public static JsonObject ReadEffects(string encoded)
    {
        string[] slots = [];
        if (encoded.StartsWith("slots:", StringComparison.Ordinal))
        {
            int end = encoded.IndexOf(':', 6);
            if (end < 0) throw new InvalidDataException("Invalid footage table");
            slots = encoded[6..end].Split(',');
            encoded = encoded[(end + 1)..];
        }
        var data = JsonNode.Parse(Convert.FromBase64String(encoded))!.AsObject();
        var resolved = new JsonObject();
        foreach (var (name, value) in data["Media"]!.AsObject())
            if (value is JsonValue v && v.TryGetValue<int>(out var slot) &&
                (uint)slot < slots.Length && ulong.TryParse(slots[slot], out var id))
                resolved[name] = "oak:" + id;
        data["Media"] = resolved;
        return data;
    }

    public string EditEffects(string expected, string json)
    {
        if (expected != EffectsSnapshot) throw new InvalidOperationException("Composition changed. Reload before editing.");
        var data = JsonNode.Parse(json)!.AsObject();
        var slots = new List<ulong>();
        var map = new JsonObject();
        foreach (var (name, reference) in data["Media"]!.AsObject())
        {
            string value = reference!.GetValue<string>();
            if (!value.StartsWith("oak:", StringComparison.Ordinal) || !ulong.TryParse(value.AsSpan(4), out var id))
                throw new InvalidDataException("Expected a footage ID");
            map[name] = slots.Count;
            slots.Add(id);
        }
        data["Media"] = map;
        string prefix = slots.Count == 0 ? "" : $"slots:{string.Join(',', slots)}:";
        var snapshot = prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(data.ToJsonString()));
        if (snapshot != expected) Change(() => session.SetEffectsSnapshot(snapshot));
        return snapshot;
    }
}
