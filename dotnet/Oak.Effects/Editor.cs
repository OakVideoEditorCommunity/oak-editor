using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Quercus;

namespace OakEffects;

public record LayerRow(int Index, string Name, string Kind, IBrush Color, IBrush Eye,
    double Start, double End, double[] Keys)
{
    public string? ParentName
    {
        get; init;
    }
    public bool Locked {get;init;}
    public string? Comment {get;init;}
    public string Detail => (Locked ? "🔒 " : "") + (ParentName == null ? Kind : $"{Kind}   ↳  {ParentName}") + (string.IsNullOrWhiteSpace(Comment)?"":" · "+Comment);
}
public record EffectRow(int Index, string Name, bool Enabled, EffectInput[] Inputs, JsonObject Vectors, IReadOnlyDictionary<string,string> Colors)
{
    internal List<RampStops.Stop>? Stops { get; init; }
    internal Action<bool>? ExpansionChanged { get; init; }
    bool expanded = true;
    public bool Expanded
    {
        get => expanded;
        set { expanded = value; ExpansionChanged?.Invoke(value); }
    }
    internal int RampMode { get; init; }
}
public sealed class EffectInput(int effect, string key, string value, bool transform = false) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    bool auto;
    public string KeyHelp=>Editor.KeyHint(KeyIcon,auto);
    internal void SetAuto(bool enabled)
    {
        auto=enabled;
        PropertyChanged?.Invoke(this,new(nameof(KeyHelp)));
    }
    internal double InitialValue { get; } = double.TryParse(value,CultureInfo.InvariantCulture,out var initial) ? initial : 0;
    public int Effect { get; } = effect;
    public string Key { get; } = key;
    public string? Caption { get; init; }
    public string KeyIcon { get; set; } = "+";
    public bool CanPick { get; init; }
    public int Component { get; init; } = -1;
    public JsonArray? Vector { get; init; }
    public IReadOnlyList<string> Options { get; init; } = [];
    public bool Choice => Options.Count > 0;
    public int Option
    {
        get => int.TryParse(Value,out int v) ? v : -1;
        set { if (value >= 0) Value=value.ToString(CultureInfo.InvariantCulture); }
    }
    public string Label => Caption ?? (transform && Editor.Specs.FirstOrDefault(s => s.Id == Key) is { } spec ? L.T(spec.Name) : Key.EndsWith("_in", StringComparison.Ordinal) ? Key[..^3] : Key);
    public string Value { get; set; } = value;
}

public sealed partial class Editor : INotifyPropertyChanged, IDisposable
{
    private static readonly string[] Colors = ["#94DBBB", "#69CEBA", "#78A6EE", "#FFB76B", "#DB8FB9"];
    private readonly Dictionary<string, string> files = new();
    private readonly List<(string Name, JsonObject Doc, double Fps)> scenes = new();
    private int sceneIndex, selection, frame, quality;
    private string error = "", backend = "", status = "Ready";
    private bool playing;
    private JsonObject doc = LayerFactory.Object(LayerFactory.Fields(("version", 1), ("root", LayerFactory.Fields(("size", new[] { 1920, 1080 }), ("duration", new[] { 10, 1 }), ("layers", Array.Empty<object>())))));
    private JsonObject Root => Resolve(doc);
    internal JsonArray Layers => Root["layers"]!.AsArray();
    public JsonObject? Selected => selection >= 0 && selection < Layers.Count ? Layers[Layers.Count - 1 - selection]!.AsObject() : null;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? RenderRequested;
    public event Action? TimelineChanged;

    // Keep one baseline per edited composition. Switching the AEP selector
    // must not hide an unsaved change in another composition.
    readonly Dictionary<int, JsonObject> baselines = new();
    readonly HashSet<int> dirty = new();
    public bool HasChanges => projectChanged || dirty.Count > 0;
    public string DisplayName => HasChanges ? DocumentName + " *" : DocumentName;

    void UpdateDirty()
    {
        if (baselines.TryGetValue(sceneIndex, out var saved) && !ReferenceEquals(saved,doc) && !JsonNode.DeepEquals(saved,doc))
            dirty.Add(sceneIndex);
        else
            dirty.Remove(sceneIndex);
        Notify(nameof(DisplayName));
    }

    public Editor()
    {
        DocumentName = L.T("Untitled");
        scenes.Add((DocumentName, doc, Fps));
        sceneIds.Add(NewSceneId());
        Reload();
    }
    public void Dispose()
    {
        playing = false;
        Paused?.Invoke();
        sampling?.Dispose();
    }
    void Notify(params string[] fields)
    {
        foreach (var f in fields)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(f));
    }

    public string DocumentName { get; private set; } = "Untitled";
    public int Width => Root["size"]![0]!.GetValue<int>();
    public int Height => Root["size"]![1]!.GetValue<int>();
    public double Fps { get; private set; } = 30;
    public double Duration => Seconds(Root["duration"]!);
    internal Rational FrameRate => Oak.Application.FrameTime.CompositionRate(Fps);
    public int Count
    {
        get
        {
            var time = Root["duration"]!;
            var duration = new Rational(time[0]!.GetValue<int>(), time[1]!.GetValue<int>());
            return (int)Math.Clamp(Oak.Application.FrameTime.Count(duration, FrameRate), 1, int.MaxValue);
        }
    }
    public string Dimensions => $"{Width} × {Height}    /    {Fps:0.###} fps";
    public string FrameInfo => L.Format("Frame {0} / {1} · {2:0.###} s", Frame + 1, Count, Duration);
    public string Timecode
    {
        get
        {
            int fps = (int)Math.Round(Fps);
            return $"{Frame / fps / 3600:00}:{Frame / fps / 60 % 60:00}:{Frame / fps % 60:00}:{Frame % fps:00}";
        }
    }
    public int Frame
    {
        get => frame;
        set
        {
            int n = Math.Clamp(value, 0, Count - 1);
            if (frame == n)
                return;
            frame = n;
            Notify(nameof(Frame), nameof(FrameInfo), nameof(Timecode));
            if (!Playing)
                SampleChannels();
            TimelineChanged?.Invoke();
            RenderRequested?.Invoke();
        }
    }
    public int Quality
    {
        get => quality;
        set
        {
            if (value is < 0 or > 3 || value == quality)
                return;
            quality = value;
            Notify(nameof(Quality));
            TimelineChanged?.Invoke();
            RenderRequested?.Invoke();
        }
    }
    public string[] Resolutions => new[] { "Full", "Half", "Quarter", "Eighth" }.Select(L.T).ToArray();
    public uint Divider => 1u << quality;
    public string Backend
    {
        get => backend; set
        {
            if (backend == value) return;
            backend = value;
            Notify(nameof(Backend));
        }
    }
    public string Status
    {
        get => L.T(status); set
        {
            status = value;
            Notify(nameof(Status));
        }
    }
    public string Error
    {
        get => error; set
        {
            error = value;
            Notify(nameof(Error), nameof(HasError));
        }
    }
    public bool HasError => error.Length != 0;
    public bool HasAudio => AudioPreview.Audible(Root);
    public event Action? Paused;
    public bool Playing
    {
        get => playing;
        set
        {
            playing = value;
            if (!value)
                Paused?.Invoke();
            Notify(nameof(PlayIcon));
            TimelineChanged?.Invoke();
            if (!value)
                SampleChannels();
        }
    }
    public Geometry PlayIcon => Geometry.Parse(Playing ? "M0,0 H4 V14 H0 Z M9,0 H13 V14 H9 Z" : "M2,0 L14,7 L2,14 Z");
    public IReadOnlyList<LayerRow> Rows { get; private set; } = [];
    public IReadOnlyList<EffectRow> Stack { get; private set; } = [];
    public string LayerCount => SelectedNodes.Count > 1 ? $"{SelectedNodes.Count} / {Layers.Count}" : Layers.Count.ToString();
    public bool HasLayer => Selected != null;
    public bool Empty => !HasLayer;
    public bool IsVector => Selected?["source"] is JsonObject s && s["vector"] != null;
    public bool IsSolid => Selected?["source"] is JsonObject s && s["solid"] is JsonObject;
    public string SolidHex => IsSolid && Selected!["source"]!["solid"]!["rgba"] is JsonArray rgba
        ? "#" + string.Concat(rgba.Select(v => v!.GetValue<int>().ToString("X2", CultureInfo.InvariantCulture)))
        : "#000000FF";
    public bool IsText => Selected?["source"] is JsonObject s && s["text"] != null;
    public bool IsMedia => MediaKey != null;
    public string? MediaKey => Selected?["source"] is JsonObject s ? (s["media"] ?? s["audio"])?["name"]?.ToString() : null;
    public string LayerName { get; set; } = "";
    public string Caption { get; set; } = "";
    internal static readonly string[] Builtins = ["Gamma", "Blur", "Sharpen", "Saturation", "Invert", "EdgeDetect", "Mirror", "Flip", "MosaicFilter", "Dilate", "Erode", "Swirl", "WhiteBalance", "Wave", "Ripple", "DirBlur", "ChromaKey", "Despill", "Stroke", "Grade", "Clamp", "Opacity", "DropShadow", "ThreeWayColor", "ColorDifferenceKey", "ColorMatrix", "ColorCorrect", "Tile", "Crop", "CornerPin", "Ramp", "Noise", "Checkerboard", "Merge", "KeyMix", "Transform", "Tint", "Vignette", "Posterize", "Perspective", "Particles"];
    internal Dictionary<string,EffectType> Plugins { get; private set; } = [];
    public string[] Effects { get; private set; } = Builtins;
    internal void LoadPlugins()
    {
        if (!EditorSession.OpenFxEnabled || Plugins.Count != 0) return;
        Plugins = EditorSession.VideoEffects().Where(e => e.OpenFx).ToDictionary(e => e.Id);
        Effects = [..Builtins,..Plugins.Keys];
        Notify(nameof(EffectNames));
    }
    internal string EffectName(string name) => Plugins.TryGetValue(name,out var plugin) ? plugin.Name : L.T(name);

    public int EffectIndex
    {
        get; set;
    }
    public string[] SceneNames => scenes.Select(s => s.Name).ToArray();
    public bool MultipleScenes => scenes.Count > 1;
    public int SceneIndex
    {
        get => sceneIndex;
        set
        {
            if (value < 0 || value >= scenes.Count || value == sceneIndex)
                return;
            if (sceneIndex >= 0 && sceneIndex < scenes.Count)
            {
                Snapshot();
                RefreshReferences();
            }
            if (!followingLink) parents.Clear();
            scope.Clear();
            sceneIndex = value;
            (DocumentName, doc, Fps) = scenes[value];
            SelectedNodes.Clear();
            frame = selection = 0;
            Reload();
        }
    }
    internal HashSet<ulong> SelectedNodes { get; } = [];
    internal void SelectOnly(int row)
    {
        if (row != Selection) Selection = row;
        else if (Selected != null && SelectedNodes.Count > 1)
        {
            SelectedNodes.Clear();
            SelectedNodes.Add(NodeId(Selected));
            Notify(nameof(Selection));
        }
    }
    internal void ClearLayerSelection()
    {
        SelectedNodes.Clear();
        Marked.Clear();
        selection = -1;
        Fields();
        Notify(nameof(Selection));
        TimelineChanged?.Invoke();
    }

    public int Selection
    {
        get => selection;
        set
        {
            if (value < 0 || value >= Layers.Count || value == selection)
                return;
            Marked.Clear();
            selection = value;
            SelectedNodes.Clear();
            SelectedNodes.Add(NodeId(Selected!));
            Fields();
            Notify(nameof(Selection));
            TimelineChanged?.Invoke();
        }
    }
    public long Version
    {
        get; private set;
    }
    internal static double Seconds(JsonNode t) => t[0]!.GetValue<int>() / (double)t[1]!.GetValue<int>();
    private LayerRow Row(JsonNode? item, int i)
    {
        var l = item!.AsObject();
        var name = l["name"]?.ToString();
        var kind = l["source"] is JsonObject s ? s.First().Key : l["source"]!.ToString();
        var start = l["start"] is { } t ? Seconds(t) : 0;
        var keys = TracksOf(l).SelectMany(track => track)
            .Select(k => start + Seconds(k!["time"]!)).Distinct().ToArray();
        var note=Note(NodeId(l));
        return new(i, string.IsNullOrWhiteSpace(name) ? $"Layer {l["id"]}" : name,
            L.T(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind)), note.Color!=null && Color.TryParse(note.Color,out var tag) ? new SolidColorBrush(tag) : Brush.Parse(Colors[i % Colors.Length]),
            Brush.Parse(l["enabled"]?.GetValue<bool>() == false ? "#555963" : "#D4D9E7"), start,
            l["end"] is { } end ? Seconds(end) : Duration, keys)
        {
            Locked=note.Locked,Comment=note.Comment,
            ParentName = l["parent"] is { } parent ? Layers.FirstOrDefault(n => n!["id"]!.ToString() == parent.ToString())?["name"]?.ToString() : null
        };
    }
    void RebuildRows()=>Rows=RenderPlan.Passes.AsEnumerable().Reverse().Select(pass=>Layers[pass.Layer]).Select(Row).ToArray();
    internal RenderGraph RenderPlan { get; private set; } = null!;
    private void Reload(bool retainStack = false, bool retainKeys = false)
    {
        if (!retainKeys) Marked.Clear();
        else Marked.RemoveWhere(m => RowKeys(m.Row,m.Id)?.Any(k=>Seconds(k!["time"]!)==m.Time)!=true);
        Version++;
        UpdateDirty();
        playing = false;
        Paused?.Invoke();
        selection = Math.Clamp(selection, -1, Math.Max(0, Layers.Count - 1));
        frame = Math.Min(frame, Count - 1);
        if (Selected == null || !SelectedNodes.Contains(NodeId(Selected))) SelectedNodes.Clear();
        SelectedNodes.IntersectWith(Layers.Select(l => NodeId(l!)));
        if (Selected != null) SelectedNodes.Add(NodeId(Selected));
        RenderPlan = new RenderGraph(this, Layers);
        RebuildRows();
        Fields(retainStack);
        Notify(nameof(Rows), nameof(Selection), nameof(Dimensions),
            nameof(FrameInfo), nameof(Timecode), nameof(LayerCount), nameof(DocumentName), nameof(PlayIcon));
        TimelineChanged?.Invoke();
        Committed?.Invoke();
        RenderRequested?.Invoke();
    }
    private void Fields(bool retainStack = false)
    {
        LayerName = HasLayer ? Rows[selection].Name : "";
        Caption = IsText ? Selected!["source"]!["text"]!["text"]!.ToString() : "";
        SampleChannels(true,retainStack);
        TextFields();
        StructureFields();

        Notify(nameof(ShowText), nameof(ShowVector), nameof(ShowSolid));
        Notify(nameof(Empty), nameof(HasLayer), nameof(IsVector), nameof(IsText), nameof(IsSolid), nameof(SolidHex), nameof(IsMedia), nameof(LayerName), nameof(Caption));

    }
    public string Json => Inside ? new JsonObject { ["version"] = 1, ["root"] = Root.DeepClone() }.ToJsonString() : doc.ToJsonString();
    public byte[] Bindings => JsonSerializer.SerializeToUtf8Bytes(files, EffectsJson.Default.DictionaryStringString);
    public static CompositionPlayer Player(string json, byte[] bindings, uint cacheMiB = 128)
    {
        using var scene = Composition.Load(Encoding.UTF8.GetBytes(json));
        return scene.CreatePlayer(bindings, cacheMiB);
    }
    public string ImportReport { get; private set; } = "";
    public bool HasReport => ImportReport.Length > 0;

    public void Open(byte[] bytes, string name, bool aep)
    {
        var list = new List<(string, JsonObject, double)>();
        string message = L.Format("Opened {0}", name);
        string warnings = "";
        var assets = new Dictionary<string, string>();
        if (aep)
        {
            var report = JsonNode.Parse(Composition.ImportAep(bytes))!;
            var entries = report["compositions"]!.AsArray();
            // Prefer a full-resolution deliverable over a helper or an empty scene.
            foreach (var c in entries.OrderBy(c => c!["referenced"]?.GetValue<bool>() == true)
                .ThenBy(c => c!["document"]!["root"]!["layers"]!.AsArray().Count == 0)
                .ThenByDescending(c => (long)c!["document"]!["root"]!["size"]![0]!.GetValue<int>() *
                    c["document"]!["root"]!["size"]![1]!.GetValue<int>()))
            {
                double f = c!["fps"]?.GetValue<double>() ?? 30;
                var title = c["name"]!.ToString();
                if (title.Length == 0 || entries.Count(e => e!["name"]!.ToString() == title) > 1)
                    title += $"  ·  #{c["id"]}";
                list.Add((title, c["document"]!.DeepClone().AsObject(), f is >= 1 and <= 240 ? f : 30));
            }
            foreach (var a in report["assets"]!.AsArray())
                assets[a!["binding"]!.ToString()] = (a["path_hint"] ?? a["name"])?.ToString() ?? "";
            warnings = string.Join("\n\n", report["warnings"]!.AsArray().Select(w => w!.ToString()));
            message = L.Format("{0} compositions · {1} import warnings · Relink media manually", list.Count, report["warnings"]!.AsArray().Count);
        }
        else
            list.Add((name, JsonNode.Parse(bytes)!.AsObject(), 30));
        if (list.Count == 0)
            throw new InvalidDataException("No supported composition");
        using var check = Composition.Load(Encoding.UTF8.GetBytes(list[0].Item2.ToJsonString()));
        ImportReport = warnings;
        Notify(nameof(ImportReport), nameof(HasReport));
        baselines.Clear();
        dirty.Clear();
        ProjectPath = null;

        projectChanged = false;
        hints.Clear();
        foreach (var (key, value) in assets)
            hints[key] = value;
        files.Clear();
        scenes.Clear();
        scenes.AddRange(list);
        sceneIds.Clear();
        sceneIds.AddRange(scenes.Select(_ => NewSceneId()));
        sceneIndex = -1;
        SceneIndex = 0;
        Notify(nameof(SceneNames), nameof(MultipleScenes), nameof(SceneIndex));
        Status = message;
    }
    public void Edit(Action<JsonArray> change, int? select = null) => EditCore(change, select, null);

    // Keep the current controls attached across color gestures. Other edits rebuild
    // the stack, invalidating callbacks from older pickers and eyedropper sessions.
    internal void EditStop(EffectRow row, int slot, double at, Oak.Application.RgbaColor? color)
    {
        if (row.Index >= Stack.Count || !ReferenceEquals(Stack[row.Index],row)) return;
        EditCore(ls =>
        {
            var fx=ls[Index]!["effects"]![row.Index]!;
            string pos=RampStops.Position(slot), key=RampStops.ColorKey(slot);
            var values=(fx["params"] ??= new JsonObject()).AsObject();
            var vectors=(fx["vectors"] ??= new JsonObject()).AsObject();
            if (at<0)
            {
                values.Remove(pos);
                vectors.Remove(key);
                if (fx["curves"] is JsonObject curves)
                {
                    curves.Remove(pos);
                    for(int i=0;i<4;i++) curves.Remove(Lane(key,i));
                }
                return;
            }
            bool adding=values[pos]==null;
            if (color==null || adding) WriteFx(fx,pos,at,autoKey:!adding);
            if (color is {} c) WriteFxVector(fx,key,new JsonArray(c.R,c.G,c.B,c.A),autoKey:!adding);
        },null,()=>{});
    }

    internal void EditColor(EffectRow row, string key, JsonArray channels)
    {
        if (row.Index >= Stack.Count || !ReferenceEquals(Stack[row.Index], row)) return;
        EditCore(ls => WriteFxVector(ls[Index]!["effects"]![row.Index]!,key,channels),
            null, () => row.Vectors[key] = channels.DeepClone());
    }

    internal void EditParameters(Action<JsonArray> change) => EditCore(change,null,null,true);

    private void EditCore(Action<JsonArray> change, int? select, Action? refreshColor, bool retainKeys=false,Action? afterValidation=null)
    {
        var next = doc.DeepClone().AsObject();
        var changedLayers=Resolve(next)["layers"]!.AsArray();
        change(changedLayers);
        foreach (var row in Rows.Where(r=>r.Locked))
        {
            var old=RowLayer(row.Index);
            if (!JsonNode.DeepEquals(old,changedLayers.FirstOrDefault(n=>NodeId(n!)==NodeId(old))))
                throw new InvalidOperationException(L.T("Unlock this layer first")+" · "+row.Name);
        }
        if (JsonNode.DeepEquals(next, doc)) return;
        var check = Composition.Load(Encoding.UTF8.GetBytes(next.ToJsonString()));
        if (Inside) check.Dispose();
        else
        {
            sampling?.Dispose();
            sampling = check;
            sampleVersion = Version + 1;
        }
        baselines.TryAdd(sceneIndex, doc);
        doc = next;
        afterValidation?.Invoke();
        selection = select ?? selection;
        refreshColor?.Invoke();
        Reload(retainStack: refreshColor != null, retainKeys: retainKeys || refreshColor != null);
    }
    public int Index => Layers.Count - 1 - Selection;
    public ulong NextId => Layers.Select(l => l!["id"]!.GetValue<ulong>()).DefaultIfEmpty().Max() + 1;
    public void Bind(string id, string path)
    {
        files[id] = path;
        projectChanged = true;
        Reload();
    }
    public void Add(JsonObject item) => Edit(ls => ls.Add((JsonNode)item), 0);
    internal static (int, int) Time(double seconds) => Oak.Application.FrameTime.CompositionTime(seconds);
    public void SetInput(EffectInput input)
    {
        double value = double.Parse(input.Value, CultureInfo.InvariantCulture);
        if (!double.IsFinite(value))
            throw new InvalidDataException("A finite value is required");
        EditParameters(ls =>
        {
            var effect = ls[Index]!["effects"]![input.Effect]!;
            WriteFx(effect,input.Key,value,input.Component,input.Vector,hold:input.Choice);
        });
    }

}
