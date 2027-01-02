using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Oak.Application;
using Quercus;

namespace OakEffects;

internal sealed record CompositionExport(Sequence Format, Rational Duration, string Json, byte[] Media)
{
    public void Encode(string path, IProgress<double> progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var player = Editor.Player(Json, Media, 0);
        player.ExportVideo(path, (int)Format.FrameRate.Numerator, (int)Format.FrameRate.Denominator, cancel, progress);
    }
}

public sealed partial class EffectsView
{
    Window Owner => (Window)TopLevel.GetTopLevel(this)!;
    internal Action<bool> HostSave = null!, HostHistory = null!;
    internal Action HostChanged = null!;
    internal Action LinkTimeline = null!;
    void LinkComposition(object? sender, RoutedEventArgs e) => LinkTimeline();
    internal void PersistScene()
    {
        if (vm.Inside) throw new InvalidOperationException("Select a top-level composition");
        if (string.IsNullOrEmpty(baseline) || !ProjectDocument.ReadEffects(baseline)["Scenes"]!.AsArray()
            .Any(s => s!["Id"]?.GetValue<string>() == vm.SceneKey))
        {
            vm.EnsureSaved();
            Commit();
        }
    }
    internal Action QueueWindow = null!;
    internal Func<string, CompositionExport, Task> Submit = null!;
    internal Action<bool,bool> ImportFootage = null!;
    ProjectDocument host = null!;
    Sequence format;
    string? baseline;
    bool syncing;
    readonly Dictionary<string,ulong> sources = [];
    internal Editor Model => vm;
    internal CompositionExport FreezeExport()
    {
        var rate = vm.FrameRate;
        var seq=new Sequence(0,vm.DocumentName,vm.Width,vm.Height,rate);
        return new(seq,new Rational(vm.Count*rate.Denominator,rate.Numerator),vm.Json,vm.Bindings);
    }
    bool readOnlyPreview;
    internal void PrepareBinPreview(ProjectDocument project, Sequence sequence)
    {
        readOnlyPreview = true;
        host = project;
        format = sequence;
        DockTop.Children.Remove(PreviewPane);
        Content = PreviewPane;
        HandleToggle.IsChecked = false;
        HandleToggle.IsVisible = PathToggle.IsVisible = Handles.IsVisible = EmptyActions.IsVisible = false;
    }

    internal void PreviewScene(string key)
    {
        Synchronize();
        int index = vm.FindScene(key);
        if (index < 0) throw new InvalidOperationException("Missing composition");
        vm.SceneIndex = index;
        vm.Frame = 0;
        Request();
    }

    internal void Connect(ProjectDocument project, Sequence sequence)
    {
        host = project;
        format = sequence;
        Synchronize();
        vm.Committed += Commit;
    }

    internal void RefreshMediaPaths()
    {
        cacheEpoch++;
        Synchronize();
        Request();
    }

    bool recoveryPending;
    internal void Synchronize() => Synchronize(null);
    void Synchronize(string? preferred)
    {
        if (syncing || closed || recoveryPending) return;
        syncing = true;
        try
        {
            var current = host.EffectsSnapshot;
            var media = host.Sources.ToDictionary(f=>f.Id, f=>f.Path);
            if (current != baseline)
            {
                var data = current.Length == 0 ? null : Editor.ReadProject(Encoding.UTF8.GetBytes(ProjectDocument.ReadEffects(current).ToJsonString()));
                sources.Clear();
                if (data == null)
                    vm.SetComposition(format.Name, format.Width, format.Height, 10, (double)format.FrameRate.Numerator / format.FrameRate.Denominator, "New project");
                else
                {
                    foreach (var (key,value) in data.Media)
                        if (value.StartsWith("oak:",StringComparison.Ordinal) && ulong.TryParse(value.AsSpan(4),out var id)) sources[key]=id;
                    var selected = preferred ?? (readOnlyPreview ? null : host.RequestedComposition);
                    var previous = vm.SceneIndex >= 0 && vm.SceneNames.Length > 0 ? vm.SceneKey : null;
                    int index = Array.FindIndex(data.Scenes, s => s.Id == (selected ?? previous));
                    bool keep = index >= 0 && data.Scenes[index].Id == previous;
                    int position = keep ? vm.Frame : 0;
                    var layer = keep && vm.HasLayer ? Editor.NodeId(vm.Selected!) : (ulong?)null;
                    vm.Restore(data with { Media = [], Selected = Math.Max(index,0),
                        Quality = vm.Quality, Frame = position },null,false);
                    if (!readOnlyPreview) host.AcknowledgeComposition();
                    if (layer != null)
                        vm.Selection = Array.FindIndex(vm.Layers.Reverse().ToArray(), l => Editor.NodeId(l!) == layer);
                }
                baseline=current;
                vm.SavedProject(null);
            }
            vm.ResolveSources(sources,media);
        }
        finally { syncing=false; }
    }

    void Commit()
    {
        if (syncing || closed || !vm.HasChanges) return;
        var map = new Dictionary<string,string>();
        foreach (var asset in vm.Assets())
            if (sources.TryGetValue(asset.Key,out var id)) map[asset.Key]="oak:"+id;
        recoveryPending = false;
        syncing=true;
        try
        {
            var json=vm.SerializeProject(map);
            var current = host.EffectsSnapshot;
            if (current == baseline)
            {
                baseline = host.EditEffects(current, json);
                vm.SavedProject(null);
            }
            else
            {
                static JsonObject Decode(string snapshot) => snapshot.Length > 0
                    ? ProjectDocument.ReadEffects(snapshot)
                    : JsonNode.Parse("""{"Version":1,"Scenes":[],"Media":{},"Report":""}""")!.AsObject();
                var merged = ProjectDocument.MergeCompositions(Decode(baseline!),JsonNode.Parse(json)!.AsObject(),
                    Decode(current),out var copies);
                host.EditEffects(current,merged.ToJsonString());
                syncing = false;
                baseline = null;
                Synchronize(copies.GetValueOrDefault(vm.SceneKey,vm.SceneKey));
                if (copies.Count > 0) vm.Status = L.T("Conflicting edits saved as a local copy");
            }
        }
        catch (Exception ex)
        {
            // Write an independent recoverable document before any destructive reload.
            try
            {
                string dir = Path.Combine(OakPaths.Current.State,"effects-recovery");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir,Guid.NewGuid().ToString("N")+".oakfx");
                File.WriteAllText(path,vm.SerializeProject());
                baseline=null;
                syncing=false;
                Synchronize();
                vm.Status=ex.Message+" · "+path;
            }
            catch (Exception recovery)
            {
                recoveryPending = true;
                vm.Status=ex.Message+" · "+recovery.Message;
                return;
            }
        }
        finally { syncing=false; }
        HostChanged();
    }

    internal void ShowPage(bool color)
    {
        Synchronize();
        ColorTools.IsVisible=color;
        LayerTools.IsVisible=!color;
        InspectorScroll.Offset=default;
        Request();
    }
    internal void Deactivate()
    {
        CancelSketch(); StopTitleSample(); PreviewGraph(0); vm.Playing=false;
        HidePlane();
    }
    void Grade(object? sender,RoutedEventArgs e)
    {
        if (sender is not Button {Tag:string name}) return;
        vm.EffectIndex=Array.IndexOf(vm.Effects,name);
        AddEffect(sender,e);
    }
    void ShowQueue(object? sender,RoutedEventArgs e) => QueueWindow();
    async void Export(object? sender,RoutedEventArgs e)
    {
        try
        {
            if(await Destination("mp4") is not { } path || closed) return;
            await Submit(path,FreezeExport());
        }
        catch(Exception ex){vm.Status=ex.Message;}
    }
    void AddMedia(object? sender,RoutedEventArgs e) => ImportFootage(false,false);
    void AddAudio(object? sender,RoutedEventArgs e) => ImportFootage(true,false);
    void Relink(object? sender,RoutedEventArgs e) => ImportFootage(false,true);

    internal void AttachSources(Footage[] items, bool audioOnly, bool relink) => Change(() =>
    {
        if (relink)
        {
            var item = items.Single();
            bool audio = vm.Selected?["source"]?["audio"] != null;
            if (vm.MediaKey is not { } key || (audio ? !item.HasAudio : item.Width <= 0))
                throw new InvalidOperationException(L.T("Incompatible media"));
            sources[key] = item.Id;
            vm.Bind(key,item.Path);
            return;
        }
        if (items.Any(item => (audioOnly || item.Width <= 0) && !item.HasAudio))
            throw new InvalidOperationException(L.T("Incompatible media"));
        var layers = new List<JsonObject>();
        var bindings = new Dictionary<string,string>();
        // Match a bound footage ID and layer kind within this composition only.
        // Explicit duplication remains available even for an identical source.
        var existing = new Dictionary<(ulong Id,bool Audio),int>();
        for (int i = 0; i < vm.Layers.Count; i++)
        {
            if (vm.Layers[i]!["source"] is not JsonObject source) continue;
            var asset = source?["media"] ?? source?["audio"];
            if (asset?["name"] is { } name && sources.TryGetValue(name.GetValue<string>(),out var id))
                existing[(id,source!["audio"] != null)] = vm.Layers.Count - 1 - i;
        }
        int? focus = null;
        ulong next = vm.NextId;
        foreach (var item in items)
        {
            bool audio = audioOnly || item.Width <= 0;
            if (existing.TryGetValue((item.Id,audio),out int index))
            {
                focus ??= index;
                continue;
            }
            var key = Guid.NewGuid().ToString("N");
            var src = new JsonObject { ["name"] = key };
            if (!audio) src["size"] = new JsonArray(vm.Width,vm.Height);
            var layer = new JsonObject { ["id"] = next++, ["name"] = Path.GetFileName(item.Path),
                ["source"] = new JsonObject { [audio ? "audio" : "media"] = src } };
            if (item.HasAudio) layer["audio"] = new JsonObject { ["gain_db"]=0, ["pan"]=0, ["mute"]=false };
            layers.Add(layer);
            bindings[key] = item.Path;
            sources[key] = item.Id;
        }
        if (layers.Count > 0) vm.AddSources(layers,bindings);
        else if (focus is int indexToSelect)
        {
            vm.Selection = indexToSelect;
            vm.Status = L.T("Layer already exists. Use Ctrl+D to duplicate it.");
        }
    });
}

public sealed partial class Editor
{
    internal event Action? Committed;
    internal void AddSources(List<JsonObject> layers, Dictionary<string,string> bindings)
    {
        foreach (var (key,path) in bindings) files[key] = path;
        Edit(ls => { foreach (var layer in layers) ls.Add((JsonNode)layer); },0);
    }
    internal void ResolveSources(Dictionary<string,ulong> ids, Dictionary<ulong,string> media)
    {
        var paths=ids.Where(p=>media.ContainsKey(p.Value)).ToDictionary(p=>p.Key,p=>media[p.Value]);
        if(files.Count==paths.Count && files.All(p=>paths.GetValueOrDefault(p.Key)==p.Value)) return;
        files.Clear();
        foreach(var pair in paths)files.Add(pair.Key,pair.Value);
        Reload();
    }
}
