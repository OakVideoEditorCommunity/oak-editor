using Oak.Application;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quercus;

namespace OakEffects;

public record SceneFile(string Name, double Fps, JsonObject Document, string? Id = null, Dictionary<string,NodeNote>? Annotations=null);
public record ProjectFile(int Version, SceneFile[] Scenes, int Selected, int Frame, int Quality,
    Dictionary<string, string> Media, string Report);
public record MediaEntry(string Key, string Path, bool Linked);

public sealed partial class Editor
{
    readonly Dictionary<string, string> hints = new();
    bool projectChanged;
    public string? ProjectPath
    {
        get; private set;
    }
    readonly List<string> sceneIds = [];
    internal string SceneKey => sceneIds[sceneIndex];
    internal int FindScene(string key) => sceneIds.IndexOf(key);
    internal void EnsureSaved() => projectChanged = true;
    static string NewSceneId() => Guid.NewGuid().ToString("N");
    void Snapshot() => scenes[sceneIndex] = (DocumentName, doc, Fps);
    public string SerializeProject(Dictionary<string,string>? bindings = null)
    {
        Snapshot();
        RefreshReferences();
        var used = bindings ?? Assets().ToDictionary(a => a.Key, a => a.Path);
        return JsonSerializer.Serialize(new ProjectFile(1, scenes.Select((s, i) => new SceneFile(s.Name, s.Fps, s.Doc, sceneIds[i],notes.GetValueOrDefault(sceneIds[i]))).ToArray(),
            SceneIndex, Frame, Quality, used, ImportReport), EffectsJson.Default.ProjectFile);
    }
    void RefreshReferences()
    {
        var resolved = CompositionReferences.Resolve(scenes.Select((s,i)=>(Id:sceneIds[i],s.Doc)).ToDictionary(x=>x.Id,x=>x.Doc));
        for (int i=0;i<scenes.Count;i++)
            scenes[i] = (scenes[i].Name,resolved[sceneIds[i]],scenes[i].Fps);
        doc = scenes[sceneIndex].Doc;
    }
    public void SavedProject(string? path)
    {
        ProjectPath = path;
        projectChanged = false;
        baselines.Clear();
        dirty.Clear();
        for (int i = 0; i < scenes.Count; i++)
            baselines[i] = scenes[i].Doc;
        Notify(nameof(DisplayName));
    }
    public static ProjectFile ReadProject(byte[] bytes)
    {
        var data = JsonSerializer.Deserialize(bytes, EffectsJson.Default.ProjectFile) ?? throw new InvalidDataException("Empty project");
        if (data.Version != 1 || data.Scenes is not { Length: > 0 } || data.Selected < 0 || data.Selected >= data.Scenes.Length ||
            data.Media == null || data.Media.Values.Any(value => value == null) || data.Report == null || data.Quality is < 0 or > 3)
            throw new InvalidDataException("Invalid Oak Effects project");
        var linked = data.Scenes.Where(s=>s.Id != null).ToDictionary(s=>s.Id!,s=>s.Document);
        var resolved = CompositionReferences.Resolve(linked);
        foreach (var scene in data.Scenes)
        {
            if (scene.Id is {} id && resolved[id] != scene.Document)
                throw new InvalidDataException("Outdated composition snapshot " + id);
            if (scene.Fps is < 1 or > 240 || scene.Name == null)
                throw new InvalidDataException("Invalid composition metadata");
            using var test = Composition.Load(Encoding.UTF8.GetBytes(scene.Document.ToJsonString()));
        }
        return data;
    }
    public void Restore(ProjectFile data, string? path, bool allowFiles)
    {
        files.Clear();
        hints.Clear();
        baselines.Clear();
        dirty.Clear();
        sceneIds.Clear();
        notes.Clear();
        foreach (var scene in data.Scenes)
        {
            var key = scene.Id ?? NewSceneId();
            if (!Guid.TryParseExact(key, "N", out _) || sceneIds.Contains(key))
                throw new InvalidDataException("Invalid composition identifier");
            sceneIds.Add(key);
            if (scene.Annotations is {} annotations) notes[key]=new(annotations);
        }
        scenes.Clear();
        foreach (var scene in data.Scenes)
            scenes.Add((scene.Name, scene.Document.DeepClone().AsObject(), scene.Fps));
        foreach (var (id, file) in data.Media)
        {
            hints[id] = file;
            if (allowFiles && Path.IsPathFullyQualified(file) && File.Exists(file))
                files[id] = file;
        }
        sceneIndex = -1;
        ImportReport = data.Report;

        ProjectPath = path;
        projectChanged = false;
        quality = data.Quality;
        // Publish the new choices before selecting, so the two-way ComboBox
        // binding cannot overwrite the restored index with its previous value.
        Notify(nameof(SceneNames), nameof(MultipleScenes), nameof(HasReport), nameof(ImportReport), nameof(Quality));
        SceneIndex = data.Selected;
        Frame = data.Frame;
        Notify(nameof(SceneIndex));
        Status = L.Format("{0} compositions · {1} linked media", scenes.Count, files.Count);
    }
    static IEnumerable<string> MediaKeys(JsonNode scene)
    {
        foreach (var layer in scene["layers"]!.AsArray())
        {
            if (layer!["source"] is not JsonObject src)
                continue;
            if ((src["media"] ?? src["audio"])?["name"] is { } name)
                yield return name.ToString();
            if (src["comp"] is { } child)
                foreach (var id in MediaKeys(child))
                    yield return id;
        }
    }
    public MediaEntry[] Assets()
    {
        Snapshot();
        return scenes.SelectMany(s => MediaKeys(s.Doc["root"]!)).Distinct()
            .Select(k => new MediaEntry(k, files.GetValueOrDefault(k) ?? hints.GetValueOrDefault(k) ?? "", files.ContainsKey(k))).ToArray();
    }
    public void Unlink(string id)
    {
        if (files.Remove(id, out var path))
            hints[id] = path;
        projectChanged = true;
        Reload();
    }
    public void SetComposition(string name, int width, int height, double seconds, double rate, string operation)
    {
        if (Inside && operation is "Settings" or "Duplicate")
            throw new InvalidOperationException(L.T("Return to the main composition first"));
        if (string.IsNullOrWhiteSpace(name) || !double.IsFinite(rate) || rate < 1 || rate > 240 || seconds <= 0 ||
            seconds * rate > int.MaxValue)
            throw new InvalidDataException("Check composition name, duration and frame rate");
        var next = operation is "New project" or "New composition"
            ? JsonNode.Parse("""{"version":1,"root":{"layers":[]}}""")!.AsObject() : doc.DeepClone().AsObject();
        var (n, d) = Time(seconds);
        next["root"]!["size"] = new JsonArray(width, height);
        next["root"]!["duration"] = new JsonArray(n, d);
        using var check = Composition.Load(Encoding.UTF8.GetBytes(next.ToJsonString()));
        if (operation == "New project")
        {
            Restore(new(1, [new(name, rate, next)], 0, 0, 0, new(), ""), null, false);
        }
        else if (operation == "Settings")
        {
            doc = next;
            DocumentName = name;
            Fps = rate;
            Snapshot();
            Reload();
        }
        else
        {
            Snapshot();
            sceneIds.Add(NewSceneId());
            scenes.Add((name, next, rate));
            // Update ComboBox choices before selection so a previous AEP scene cannot be reselected.
            Notify(nameof(SceneNames), nameof(MultipleScenes));
            SceneIndex = scenes.Count - 1;
        }
        projectChanged = true;
        if (operation == "Settings") Notify(nameof(SceneNames));
        Notify(nameof(SceneIndex), nameof(DisplayName));
        Committed?.Invoke();
    }
    public void ImportScenes(ProjectFile other, string? prefix = null,
        bool replaceDraft = false)
    {
        // Binding names such as asset-14 are local to each AEP. Scope them
        // together so nested and top-level copies keep sharing one reference.
        prefix ??= Guid.NewGuid().ToString("N") + "/";
        var ids = other.Scenes.Select(_=>NewSceneId()).ToArray();
        var redirects = other.Scenes.Select((s,i)=>(s.Id,New:ids[i])).Where(x=>x.Id != null).ToDictionary(x=>x.Id!,x=>x.New);
        void Remap(JsonNode scene)
        {
            foreach (var l in scene["layers"]!.AsArray())
            {
                if (l!["comp_ref"] is {} reference) l["comp_ref"] = redirects[reference.ToString()];
                if (l["source"] is not JsonObject src)
                    continue;
                if ((src["audio"] ?? src["media"]) is { } asset)
                {
                    var key = asset["name"]!.ToString();
                    asset["name"] = prefix + key;
                }
                if (src["comp"] is { } child)
                    Remap(child);
            }
        }
        var added = new List<(string, JsonObject, double)>();
        foreach (var item in other.Scenes)
        {
            var copy = item.Document.DeepClone().AsObject();
            Remap(copy["root"]!);
            using var check = Composition.Load(Encoding.UTF8.GetBytes(copy.ToJsonString()));
            added.Add((item.Name, copy, item.Fps));
        }
        Snapshot();
        if (replaceDraft && scenes.Count == 1 && Layers.Count == 0 && !HasChanges)
        {
            scenes.Clear();
            sceneIds.Clear();
            notes.Clear();
            baselines.Clear();
            sceneIndex = -1;
        }
        foreach (var (id, file) in other.Media)
            hints[prefix + id] = file;
        if (other.Report.Length > 0)
            ImportReport = (ImportReport + "\n\n" + other.Report).Trim();
        int first = scenes.Count;
        scenes.AddRange(added);
        sceneIds.AddRange(ids);
        for(int i=0;i<ids.Length;i++)
            if (other.Scenes[i].Annotations is {} imported) notes[ids[i]]=new(imported);
        projectChanged = true;
        Notify(nameof(SceneNames), nameof(MultipleScenes), nameof(ImportReport), nameof(HasReport));
        SceneIndex = first + other.Selected;
        Notify(nameof(SceneIndex));
        Status = L.Format("Imported {0} compositions · Relink media in Project", added.Count);
    }
    public void Nest(int index)
    {
        Snapshot();
        var target = scenes[index];
        CheckReference(index, new HashSet<int>());
        void CheckReference(int i, HashSet<int> visited)
        {
            if (i == sceneIndex) throw new InvalidOperationException("Circular composition reference");
            if (!visited.Add(i)) return;
            foreach (var link in CompositionReferences.Links(scenes[i].Doc["root"]!))
                CheckReference(FindScene(link["comp_ref"]!.ToString()),visited);
        }
        var item = LayerFactory.Object(LayerFactory.Fields(("id", NextId), ("name", target.Name)));
        item["comp_ref"] = sceneIds[index];
        item["source"] = new JsonObject { ["comp"] = target.Doc["root"]!.DeepClone() };
        Add(item);
    }
    public void MoveLayer(int offset)
    {
        var dest = Index + offset;
        if (dest < 0 || dest >= Layers.Count)
            return;
        Edit(ls => { var item = ls[Index]; ls.RemoveAt(Index); ls.Insert(dest, item); }, Selection - offset);
    }
    public void Duplicate()
    {
        var item = Selected!.DeepClone().AsObject();
        item["id"] = NextId;
        item.Remove("graph_output");
        item.Remove("graph_position");
        item["name"] = LayerName + " copy";
        Edit(ls => ls.Insert(Index + 1, item));
    }
    public void AddMask(bool ellipse = false, int polygonSides = 0) => Edit(ls =>
    {
        var l = ls[Index]!;
        var size = (l["source"] as JsonObject)?.First().Value?["size"];
        double x = (size?[0]?.GetValue<int>() ?? Width) / 4.0, y = (size?[1]?.GetValue<int>() ?? Height) / 4.0;
        var bounds = new Avalonia.Rect(0,0,4*x,4*y);
        if (IsVector)
            bounds = PathCanvas.VectorInk(this,l["source"]!["vector"]!.AsObject(),bounds);
        else if (IsText)
        {
            try { bounds = TextInk(); }
            catch (InvalidDataException) { /* Fall back to layout bounds. */ }
        }
        x = bounds.Width/4;
        y = bounds.Height/4;
        var masks = (l["masks"] ??= new JsonArray()).AsArray();
        double[] V(double a, double b) => [a, b, 0, 0, 0, 0];
        double a = x * 0.5522847498, b = y * 0.5522847498;
        double[][] vertices = polygonSides > 0
            ? LayerFactory.Polygon(2*x,2*y,Math.Min(x,y),Math.Clamp(polygonSides,3,128))
            : ellipse
            ? [[2 * x, y, -a, 0, a, 0], [3 * x, 2 * y, 0, -b, 0, b], [2 * x, 3 * y, a, 0, -a, 0], [x, 2 * y, 0, b, 0, -b]]
            : [V(x, y), V(3 * x, y), V(3 * x, 3 * y), V(x, 3 * y)];
        foreach (var vertex in vertices)
        {
            vertex[0] += bounds.Left;
            vertex[1] += bounds.Top;
        }
        masks.Add((JsonNode)LayerFactory.Object(LayerFactory.Fields(("keys", new[] { LayerFactory.Fields(("time", new[] { 0, 1 }), ("vertices", vertices)) }))));
    });
}

[System.Text.Json.Serialization.JsonSerializable(typeof(ProjectFile))]
[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string,string>))]
internal partial class EffectsJson : System.Text.Json.Serialization.JsonSerializerContext { }
