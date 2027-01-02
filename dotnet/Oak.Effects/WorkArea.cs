using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OakEffects;

public sealed partial class Editor
{
    internal int LoopStart => Root["work_area"] is JsonArray area ? Math.Clamp((int)Math.Round(Seconds(area[0]!) * Fps), 0, Count - 1) : 0;
    internal int LoopEnd => Root["work_area"] is JsonArray area ? Math.Clamp((int)Math.Round(Seconds(area[1]!) * Fps), LoopStart + 1, Count) : Count;
    internal IEnumerable<double> Markers(JsonNode? layer = null)
    {
        if ((layer ?? Root)["markers"] is JsonArray markers)
            foreach (var t in markers)
                yield return Seconds(t!);
    }
    internal void ResizeWorkArea(int start, int end)
    {
        if (start < 0 || end > Count || end <= start) throw new ArgumentOutOfRangeException();
        if (start == LoopStart && end == LoopEnd) return;
        Edit(ls => ls.Parent!.AsObject()["work_area"] = new JsonArray(Stamp(start / Fps), Stamp(end / Fps)));
    }

    internal void SetRange(string command)
    {
        Edit(ls =>
        {
            var scene = ls.Parent!.AsObject();
            if (command == "reset")
            {
                scene.Remove("work_area");
                return;
            }
            if (command is "begin" or "end")
            {
                int first = command == "begin" ? Frame : Math.Min(LoopStart, Frame);
                int end = command == "end" ? Frame + 1 : Math.Max(LoopEnd, Frame + 1);
                scene["work_area"] = new JsonArray(Stamp(first / Fps), Stamp(end / Fps));
                return;
            }
            bool local = command == "layerMark";
            var target = local ? ls[Index]! : scene;
            var list = (target["markers"] ??= new JsonArray()).AsArray();
            double time = local ? LocalTime : Frame / Fps;
            var existing = list.FirstOrDefault(t => Math.Abs(Seconds(t!) - time) * Fps < 0.5);
            if (existing != null)
                list.Remove(existing);
            else
                list.Add((JsonNode)Stamp(time));
        });
    }
    internal string SaveMotion()
    {
        var data = new JsonObject();
        foreach (var spec in Specs)
        {
            if (Track(spec.Id) is not { } track)
                continue;
            var keys = new JsonArray();
            foreach (var key in track)
                if (Marked.Count == 0 || Marked.Contains((Selection,spec.Id, Seconds(key!["time"]!))))
                    keys.Add(key!.DeepClone());
            if (keys.Count > 0)
                data[spec.Id] = keys;
        }
        if (data.Count == 0)
            throw new InvalidOperationException(L.T("Select keys or move to a keyframe"));
        return data.ToJsonString();
    }
    internal void LoadMotion(string json)
    {
        var data = JsonNode.Parse(json)!.AsObject();
        var known = Specs.Select(s => s.Id).ToHashSet();
        var pairs = data.SelectMany(p => p.Value!.AsArray().Select(k => (Id: p.Key, Key: k!, Time: Seconds(k!["time"]!)))).ToArray();
        if (pairs.Length == 0 || pairs.Any(p => !known.Contains(p.Id) || !double.IsFinite(p.Time)))
            throw new InvalidDataException();
        double delta = LocalTime - pairs.Min(p => p.Time);
        Edit(ls =>
        {
            foreach (var (id, key, time) in pairs)
            {
                var clone = key.DeepClone();
                clone["time"] = Stamp(time + delta);
                Put(Curve(ls[Index]!, id), clone, true);
            }
        });
    }
}
public sealed partial class EffectsView
{
    async void MotionFile(object? sender, RoutedEventArgs e)
    {
        if (!vm.HasLayer)
            return;
        try
        {
            if (sender is Control { Tag: "saveMotion" })
            {
                var json = vm.SaveMotion();
                if (await Destination("oakmotion") is { } path)
                    await File.WriteAllTextAsync(path, json);
            }
            else if (await Pick("Animation presets", "*.oakmotion") is { } path)
            {
                if (new FileInfo(path).Length > 8 * 1024 * 1024)
                    throw new InvalidDataException();
                vm.LoadMotion(File.ReadAllText(path));
            }
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }
}
