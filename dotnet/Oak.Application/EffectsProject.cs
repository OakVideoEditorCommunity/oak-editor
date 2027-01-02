using Quercus;
using System.Text;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public int CreateClipComposition(Sequence seq, ulong clip, string? title = null)
    {
        var track = Tracks(seq.Id).Single(t => t.Blocks.Any(b => b.Id == clip && b.IsClip));
        var block = track.Blocks.Single(b => b.Id == clip);
        var item = Sources.Single(f => f.Id == block.FootageId);
        static double Seconds(Rational t) => (double)t.Numerator / t.Denominator;
        var duration = Seconds(block.End) - Seconds(block.Start);
        var clock = new EditorSession.EffectClock(Seconds(block.Start), Seconds(block.MediaIn), duration, block.Speed, block.Reversed);
        bool video = track.Media == TrackMedia.Video && item.Width > 0;
        var key = Guid.NewGuid().ToString("N");
        var source = new JsonObject { ["name"] = key };
        if (video) source["size"] = new JsonArray(seq.Width, seq.Height);
        var layer = new JsonObject
        {
            ["id"] = 1, ["name"] = block.Name,
            ["source"] = new JsonObject { [video ? "media" : "audio"] = source }
        };
        if (item.HasAudio) layer["audio"] = new JsonObject();
        if (!block.Reversed && block.Speed == 1)
            layer["source_in"] = new JsonArray(block.MediaIn.Numerator, block.MediaIn.Denominator);
        else
        {
            JsonObject Point(double t) => new() { ["time"] = Stamp(t), ["value"] = clock.At(clock.Start + t) };
            layer["curves"] = new JsonObject { ["source_time"] = new JsonArray(Point(0), Point(duration)) };
        }
        var name = string.IsNullOrWhiteSpace(block.Name) ? Path.GetFileNameWithoutExtension(item.Path) : block.Name;
        return CreateComposition(title?.Trim() ?? name, seq.Width, seq.Height, duration, Seconds(seq.FrameRate), layer, key, item.Id);
    }

    private static JsonArray Stamp(double t)
    {
        var (n,d) = FrameTime.CompositionTime(t);
        return new JsonArray(n,d);
    }

    public int CreateComposition(string name, int width, int height, double duration, double fps, ulong? folder = null) =>
        CreateComposition(name, width, height, duration, fps, null, null, 0, folder);

    private int CreateComposition(string name, int width, int height, double duration, double fps,
        JsonObject? layer, string? key, ulong footage, ulong? folder = null)
    {
        if (string.IsNullOrWhiteSpace(name) || !double.IsFinite(fps) || fps is < 1 or > 240 ||
            duration <= 0 || duration * fps > int.MaxValue) throw new ArgumentException("Invalid composition settings");
        var expected = EffectsSnapshot;
        var data = expected.Length == 0
            ? new JsonObject { ["Version"]=1, ["Scenes"]=new JsonArray(), ["Quality"]=0, ["Media"]=new JsonObject(), ["Report"]="" }
            : ReadEffects(expected);
        var scenes = data["Scenes"]!.AsArray();
        if (scenes.Count >= 4096) throw new InvalidOperationException("Too many compositions");
        var root = new JsonObject { ["size"]=new JsonArray(width,height), ["duration"]=Stamp(duration),
            ["layers"]=layer == null ? new JsonArray() : new JsonArray(layer) };
        var doc = new JsonObject { ["version"]=1, ["root"]=root };
        using var check = Composition.Load(Encoding.UTF8.GetBytes(doc.ToJsonString()));
        if (key != null) data["Media"]![key] = "oak:" + footage;
        data["Selected"] = scenes.Count;
        data["Frame"] = 0;
        scenes.Add((JsonNode)new JsonObject { ["Id"]=Guid.NewGuid().ToString("N"), ["Name"]=name, ["Fps"]=fps, ["Document"]=doc });
        if (folder is ulong parent)
        {
            if (!BinEntries.Any(e => e.Id == parent && e.Folder != null)) throw new ArgumentException("Missing folder");
            (data["SceneFolders"] ??= new JsonObject())[scenes[^1]!["Id"]!.ToString()] = parent;
        }
        EditEffects(expected,data.ToJsonString());
        RequestedComposition = scenes[^1]!["Id"]!.ToString();
        return scenes.Count - 1;
    }

    public void PlaceComposition(Sequence sequence, long start, string id, ulong? track = null)
    {
        var scene = ReadEffects(EffectsSnapshot)["Scenes"]!.AsArray().Single(s => s!["Id"]?.GetValue<string>() == id)!;
        var duration = scene["Document"]!["root"]!["duration"]!;
        var seconds = new Rational(duration[0]!.GetValue<long>(), duration[1]!.GetValue<long>());
        var end = checked(start + FrameTime.Count(seconds, sequence.FrameRate));
        var name = scene["Name"]!.GetValue<string>();
        Change(() => session.PlaceComposition(sequence.Id, start, end, id, name, track));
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
        if (data.Remove("SceneFolders", out var folders) && folders is JsonObject links)
        {
            var parents = new JsonObject();
            foreach (var (key, reference) in links)
                if (reference is JsonValue slotValue && slotValue.TryGetValue<int>(out int index) &&
                    (uint)index < slots.Length && ulong.TryParse(slots[index], out ulong parent))
                    parents[key] = parent;
            data["SceneFolders"] = parents;
        }
        return data;
    }

    public void RenameComposition(string key, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var expected = EffectsSnapshot;
        var data = ReadEffects(expected);
        var scene = data["Scenes"]!.AsArray().Single(s => s!["Id"]?.ToString() == key)!;
        scene["Name"] = name.Trim();
        EditEffects(expected, data.ToJsonString());
    }

    public void DeleteCompositions(string[] keys)
    {
        if (keys.Length == 0) return;
        var snapshot = WithoutCompositions(keys);
        Change(() => session.SetEffectsSnapshot(snapshot));
    }

    public bool CompositionsInUse(string[] keys)
    {
        if (keys.Length == 0) return false;
        return keys.Any(UsesScene) || ReadEffects(EffectsSnapshot)["Scenes"]!.AsArray().Any(s =>
            !keys.Contains(s!["Id"]!.ToString()) && s["Document"]?["root"] is {} root &&
            CompositionReferences.Links(root).Any(l=>keys.Contains(l["comp_ref"]!.ToString())));
    }

    private string WithoutCompositions(string[] keys)
    {
        var expected = EffectsSnapshot;
        var data = ReadEffects(expected);
        var scenes = data["Scenes"]!.AsArray();
        var active = scenes[data["Selected"]!.GetValue<int>()]!;
        var targets = keys.Distinct().Select(key =>
            scenes.Single(s => s!["Id"]?.ToString() == key)!).ToArray();
        if (CompositionsInUse(keys)) throw new InvalidOperationException("Composition in use");
        foreach (var target in targets) scenes.Remove(target);
        if (scenes.Count == 0)
        {
            if (expected != EffectsSnapshot) throw new InvalidOperationException("Composition changed");
            return "";
        }
        int index = scenes.IndexOf(active);
        data["Selected"] = Math.Max(index, 0);
        if (index < 0) data["Frame"] = 0;
        return EncodeEffects(expected, data);
    }

    public void MoveCompositions(string[] keys, ulong? destination, bool duplicate = false)
    {
        var snapshot = WithMovedCompositions(keys, destination, duplicate);
        if (snapshot != EffectsSnapshot) Change(() => session.SetEffectsSnapshot(snapshot));
    }

    private string WithMovedCompositions(string[] keys, ulong? destination, bool duplicate)
    {
        if (destination.HasValue && !BinEntries.Any(e => e.Id == destination && e.Folder != null))
            throw new ArgumentException("Missing folder");
        var expected = EffectsSnapshot;
        var data = ReadEffects(expected);
        var parents = (data["SceneFolders"] ??= new JsonObject()).AsObject();
        foreach (var key in keys)
        {
            var scenes = data["Scenes"]!.AsArray();
            var source = scenes.FirstOrDefault(s => s!["Id"]?.ToString() == key)
                ?? throw new InvalidOperationException("Missing composition");
            string target = key;
            if (duplicate)
            {
                if (scenes.Count >= 4096) throw new InvalidOperationException("Too many compositions");
                var clone = source.DeepClone();
                target = Guid.NewGuid().ToString("N");
                clone["Id"] = target;
                clone["Name"] = source["Name"]!.ToString() + " (2)";
                scenes.Add(clone);
            }
            if (destination is ulong folder) parents[target] = folder;
            else parents.Remove(target);
        }
        return EncodeEffects(expected, data);
    }

    public string EditEffects(string expected, string json)
    {
        if (expected != EffectsSnapshot) throw new InvalidOperationException("Composition changed. Reload before editing.");
        var snapshot = EncodeEffects(expected, JsonNode.Parse(json)!.AsObject());
        if (snapshot != expected) Change(() => session.SetEffectsSnapshot(snapshot));
        return snapshot;
    }

    private static string EncodeEffects(string expected, JsonObject data)
    {
        CompositionReferences.Refresh(data["Scenes"]!.AsArray());
        // Keep v1 fields readable without sharing anyone's playhead or quality.
        data["Selected"] = 0;
        data["Frame"] = 0;
        data["Quality"] = 0;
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
        // Folder node IDs are remapped on database reload just like footage IDs.
        var previous = expected.Length > 0 ? ReadEffects(expected) : null;
        if (data["MissingMedia"] == null && previous?["MissingMedia"] is { } missing)
            data["MissingMedia"] = missing.DeepClone();
        if (data["MissingMedia"] is JsonObject hints)
            foreach (var key in map.Select(p => p.Key)) hints.Remove(key);
        var parents = data["SceneFolders"] ?? previous?["SceneFolders"];
        if (parents is JsonObject)
        {
            var links = new JsonObject();
            foreach (var scene in data["Scenes"]!.AsArray())
                if (scene!["Id"]?.ToString() is string key && parents[key] is JsonValue node &&
                    node.TryGetValue<ulong>(out var folder))
                {
                    links[key] = slots.Count;
                    slots.Add(folder);
                }
            data.Remove("SceneFolders");
            if (links.Count > 0) data["SceneFolders"] = links;
        }
        string prefix = slots.Count == 0 ? "" : $"slots:{string.Join(',', slots)}:";
        return prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(data.ToJsonString()));
    }

    // Folder, new footage and all compositions share one journal operation.
    public void ImportCompositionBundle(string name, string json, Dictionary<string,string> paths, ulong? parent)
    {
        var incoming = JsonNode.Parse(json)!.AsObject();
        var added = incoming["Scenes"]!.AsArray();
        var expected = EffectsSnapshot;
        var data = expected.Length == 0 ? new JsonObject
        {
            ["Version"]=1, ["Scenes"]=new JsonArray(), ["Quality"]=0, ["Media"]=new JsonObject()
        } : ReadEffects(expected);
        var scenes = data["Scenes"]!.AsArray();
        if (added.Count == 0 || scenes.Count + added.Count > 4096) throw new InvalidDataException("Invalid composition count");
        var requested = added[incoming["Selected"]!.GetValue<int>()]!["Id"]!.ToString();
        data["Frame"] = 0;
        data["Report"] = (data["Report"]?.ToString() + "\n" + incoming["Report"]?.ToString()).Trim();
        var links = data["SceneFolders"] ??= new JsonObject();
        foreach (var (key,value) in incoming["Media"]!.AsObject())
        {
            if (paths.ContainsKey(key)) continue;
            string hint = value?.ToString().Replace('\\','/') ?? "";
            int start = hint.LastIndexOf("(Footage)/", StringComparison.OrdinalIgnoreCase);
            (data["MissingMedia"] ??= new JsonObject())[key] = start < 0 ? Path.GetFileName(hint) : hint[start..];
        }
        MediaGroup("Import After Effects project", () =>
        {
            ulong? folder = parent;
            if (added.Count > 1)
            {
                folder = session.CreateFolder(name);
                if (parent.HasValue) session.MoveImported(folder.Value, parent.Value);
            }
            foreach (var group in paths.GroupBy(pair => pair.Value, PathComparer))
            {
                var id = session.Import(group.Key);
                if (folder.HasValue) session.MoveImported(id,folder.Value);
                foreach (var pair in group) data["Media"]![pair.Key] = "oak:" + id;
            }
            foreach (var scene in added)
            {
                scenes.Add(scene!.DeepClone());
                if (folder.HasValue) links[scene["Id"]!.ToString()] = folder.Value;
            }
            session.SetEffectsSnapshot(EncodeEffects(expected,data));
        });
        RequestedComposition = requested;
    }

    public Dictionary<string,string> MissingCompositionMedia(ulong folder)
    {
        var snapshot = EffectsSnapshot;
        if (snapshot.Length == 0) return [];
        var data = ReadEffects(snapshot);
        if (data["MissingMedia"] is not JsonObject missing) return [];
        var results = new Dictionary<string,string>();
        void Visit(JsonNode root)
        {
            foreach (var layer in root["layers"]!.AsArray())
            {
                if (layer!["source"] is not JsonObject src) continue;
                if (src["comp"] is { } child) Visit(child);
                if ((src["media"] ?? src["audio"])?["name"]?.ToString() is { } id && missing[id] is { } hint)
                    results[id] = hint.ToString();
            }
        }
        foreach (var scene in data["Scenes"]!.AsArray())
            if (data["SceneFolders"]?[scene!["Id"]!.ToString()]?.GetValue<ulong>() == folder)
                Visit(scene["Document"]!["root"]!);
        return results;
    }

    public void BindMissingCompositionMedia(ulong folder, Dictionary<string,string> paths)
    {
        var expected = EffectsSnapshot;
        var data = ReadEffects(expected);
        var missing = MissingCompositionMedia(folder);
        if (paths.Count == 0 || paths.Keys.Any(key => !missing.ContainsKey(key))) throw new InvalidOperationException("Missing binding changed");
        MediaGroup("Locate composition media", () =>
        {
            foreach (var group in paths.GroupBy(pair => pair.Value, PathComparer))
            {
                var id = session.Import(group.Key);
                session.MoveImported(id,folder);
                foreach (var pair in group) data["Media"]![pair.Key] = "oak:" + id;
            }
            session.SetEffectsSnapshot(EncodeEffects(expected,data));
        });
    }
}
