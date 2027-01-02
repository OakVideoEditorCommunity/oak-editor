using Quercus;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public void CopyCompositionTree(string key)
    {
        var expected = EffectsSnapshot;
        var data = ReadEffects(expected);
        var scenes = data["Scenes"]!.AsArray();
        var parents = (data["SceneFolders"] ??= new JsonObject()).AsObject();
        var originals = scenes.OfType<JsonObject>().ToDictionary(s => s["Id"]!.ToString());
        var copied = new Dictionary<string,string>();
        string Copy(string id)
        {
            if (copied.TryGetValue(id, out var ready)) return ready;
            if (scenes.Count >= 4096) throw new InvalidOperationException("Too many compositions");
            var clone = originals[id].DeepClone();
            var next = copied[id] = Guid.NewGuid().ToString("N");
            clone["Id"] = next;
            clone["Name"] = clone["Name"] + " (2)";
            scenes.Add(clone);
            if (parents[id] is {} folder) parents[next] = folder.DeepClone();
            foreach (var link in CompositionReferences.Links(clone["Document"]!["root"]!))
                link["comp_ref"] = Copy(link["comp_ref"]!.ToString());
            return next;
        }
        Copy(key);
        EditEffects(expected, data.ToJsonString());
    }

    public IEnumerable<(string Name, Action<string> Replace)> CompositionUses(string key)
    {
        var expected = EffectsSnapshot;
        var data = ReadEffects(expected);
        var scenes = data["Scenes"]!.AsArray();
        void Check(string next)
        {
            if (EffectsSnapshot != expected || !scenes.Any(s => s!["Id"]!.ToString() == next))
                throw new InvalidOperationException("Composition changed");
        }
        foreach (var scene in scenes.OfType<JsonObject>())
        {
            var links = CompositionReferences.Links(scene["Document"]!["root"]!)
                .Where(l => l["comp_ref"]!.ToString() == key).ToList();
            if (links.Count == 0) continue;
            yield return ($"FX · {scene["Name"]} × {links.Count}", next =>
            {
                Check(next);
                foreach (var link in links) link["comp_ref"] = next;
                try { EditEffects(expected, data.ToJsonString()); }
                finally { foreach (var link in links) link["comp_ref"] = key; }
            });
        }
        foreach (var seq in Sequences)
        foreach (var track in Tracks(seq.Id).Where(t => t.Media == TrackMedia.Video))
        foreach (var block in track.Blocks.Where(b => b.IsClip))
        {
            if (LinkedScene(Graph(seq.Id, block.Id)) != key) continue;
            yield return ($"▤ · {seq.Name} #{block.Id}", next =>
            {
                Check(next);
                var graph = Graph(seq.Id, block.Id);
                if (LinkedScene(graph) != key) throw new InvalidOperationException("Clip changed");
                var node = graph.Nodes.First(n => n.Type == EditorSession.CompositionType && graph.Chain.Contains(n.Id));
                SetParameter(graph, node.Id, Parameters(graph,node.Id).Single(p => p.Id == "scene_id"), next);
            });
        }
    }
}
