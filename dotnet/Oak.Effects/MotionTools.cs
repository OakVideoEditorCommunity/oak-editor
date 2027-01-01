using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OakEffects;

public sealed partial class Editor
{
    internal readonly HashSet<(string Id, double Time)> Marked = [];
    readonly List<(string Id, double Offset, JsonNode Key)> clipboard = [];
    internal static double Scalar(JsonNode? n) => n == null ? 0 : double.Parse(n.ToString(), CultureInfo.InvariantCulture);
    internal void MarkLayerKey(double time, bool extend)
    {
        if (!extend) Marked.Clear();
        foreach (var spec in AllSpecs)
        {
            if (Selected?["expressions"]?[spec.Id] != null || Track(spec.Id) is not { } keys) continue;
            foreach (var key in keys)
            {
                double local = Seconds(key!["time"]!);
                if (Math.Abs(local + Rows[Selection].Start - time) < 1e-8) Marked.Add((spec.Id,local));
            }
        }
        TimelineChanged?.Invoke();
    }

    internal void MarkAll()
    {
        Marked.Clear();
        foreach (var spec in VisibleSpecs)
            if (Track(spec.Id) is { } track && Selected?["expressions"]?[spec.Id] == null)
                foreach (var k in track)
                    Marked.Add((spec.Id, Seconds(k!["time"]!)));
        TimelineChanged?.Invoke();
    }
    internal void CopyKeys()
    {
        clipboard.Clear();
        if (Marked.Count == 0)
        {
            CopyKey();
            return;
        }
        var start = Marked.Min(k => k.Time);
        foreach (var (id, t) in Marked)
        {
            var key = Track(id)!.First(k => Seconds(k!["time"]!) == t)!;
            clipboard.Add((id, t - start, key.DeepClone()));
        }
        Status = L.T("Key copied");
    }
    static JsonArray Curve(JsonNode layer, string id)
    {
        var curves = Curves(layer,id);
        if (layer["expressions"]?[id] != null)
            throw new InvalidOperationException(L.T("Controlled by an expression"));
        return (curves[LocalKey(id)] ??= new JsonArray()).AsArray();
    }
    static void Put(JsonArray keys, JsonNode key, bool overwrite)
    {
        double time = Seconds(key["time"]!);
        var i = keys.TakeWhile(n => Seconds(n!["time"]!) < time - 1e-8).Count();
        if (i < keys.Count && Math.Abs(Seconds(keys[i]!["time"]!) - time) < 1e-8)
        {
            if (!overwrite)
                throw new InvalidOperationException(L.T("Keys would overlap"));
            keys.RemoveAt(i);
        }
        keys.Insert(i, key);
    }
    internal void PasteKeys()
    {
        if (clipboard.Count == 0)
        {
            PasteKey();
            return;
        }
        if (!HasLayer)
            return;
        Edit(ls =>
        {
            foreach (var (id, offset, original) in clipboard)
            {
                var key = original.DeepClone();
                key["time"] = Stamp(LocalTime + offset);
                Put(Curve(ls[Index]!, id), key, true);
            }
        });
    }
    internal void Batch(string command, double delta = 0)
    {
        if (!HasLayer)
            return;
        if (Marked.Count == 0 && AtKey(ActiveId) is { } k)
            Marked.Add((ActiveId, Seconds(k["time"]!)));
        if (Marked.Count == 0)
            throw new InvalidOperationException(L.T("Select keys or move to a keyframe"));
        var pivot = Marked.Min(k => k.Time);
        var scale = command == "double" ? 2 : command == "half" ? 0.5 : 1;
        var updated = new List<(string, double)>();
        Edit(ls =>
        {
            foreach (var group in Marked.GroupBy(k => k.Id))
            {
                var keys = Curve(ls[Index]!, group.Key);
                var moving = new List<JsonNode>();
                foreach (var (_, t) in group)
                {
                    int i = keys.TakeWhile(k => Seconds(k!["time"]!) != t).Count();
                    var key = keys[i]!;
                    if (command is "ease" or "in" or "out" or "smoothPath")
                    {
                        Ease(keys, i, command);
                        updated.Add((group.Key, t));
                        continue;
                    }
                    keys.RemoveAt(i);
                    if (command == "remove")
                        continue;
                    key["time"] = Stamp(pivot + (t - pivot) * scale + delta);
                    foreach (var part in new[] { "incoming", "outgoing" })
                        if (key[part] is JsonArray h)
                            h[0] = Scalar(h[0]) * scale;
                    moving.Add(key);
                    updated.Add((group.Key, Seconds(key["time"]!)));
                }
                foreach (var key in moving)
                    Put(keys, key, false);
                if (keys.Count == 0) Curves(ls[Index]!,group.Key).Remove(LocalKey(group.Key));
            }
        });
        Marked.UnionWith(updated);
        TimelineChanged?.Invoke();
    }
    static void Ease(JsonArray keys, int i, string command)
    {
        var k = keys[i]!;
        foreach (int sign in new[] { -1, 1 })
        {
            if (i + sign < 0 || i + sign >= keys.Count)
                continue;
            var adjacent = keys[i + sign]!;
            string side = sign < 0 ? "incoming" : "outgoing";
            double dt = (Seconds(adjacent["time"]!) - Seconds(k["time"]!)) / 3;
            if (command == "smoothPath")
            {
                // A shared velocity on both sides preserves C1 continuity even at uneven times.
                var left = keys[Math.Max(0, i - 1)]!;
                var right = keys[Math.Min(keys.Count - 1, i + 1)]!;
                double velocity = (Scalar(right["value"]) - Scalar(left["value"])) /
                    (Seconds(right["time"]!) - Seconds(left["time"]!));
                k[side] = new JsonArray(dt, dt * velocity);
            }
            else if (command == (sign < 0 ? "out" : "in"))
            {
                if (k["mode"]?.ToString() != "bezier")
                    k[side] = new JsonArray(dt, (Scalar(adjacent["value"]) - Scalar(k["value"])) / 3);
            }
            else
                k[side] = new JsonArray(dt, 0);
        }
        k["mode"] = "bezier";
    }
    internal void Preset(string preset)
    {
        if (!HasLayer)
            return;
        Edit(ls =>
        {
            var layer = ls[Index]!;
            void Pair(string id, double a, double b)
            {
                var keys = Curve(layer, id);
                var t = LocalTime;
                foreach (var (offset, value) in new[] { (0d, a), (0.6, b) })
                {
                    Put(keys, new JsonObject { ["time"] = Stamp(t + offset), ["value"] = value, ["mode"] = "bezier", ["incoming"] = new JsonArray(-0.2, 0), ["outgoing"] = new JsonArray(0.2, 0) }, true);
                }
            }
            double Read(string id) => Channels.Single(c => c.Spec.Id == id).Initial / Specs.Single(s => s.Id == id).Factor;
            switch (preset)
            {
                case "rise":
                    Pair("y", Read("y") + Height * 0.1, Read("y"));
                    goto case "fade";
                case "fade":
                    Pair("opacity", 0, 1);
                    break;
                case "pop":
                    foreach (var id in new[] { "scale_x", "scale_y" })
                        Pair(id, 0, Read(id));
                    break;
                case "spin":
                    Pair("rotation", Read("rotation"), Read("rotation") + 360);
                    break;
                case "reveal":
                    if (!IsText)
                        throw new InvalidOperationException(L.T("Select a text layer"));
                    layer["source"]!["text"]!["animator"] = LayerFactory.Object(LayerFactory.Fields(("motion", "Reveal"), ("unit", "Grapheme"), ("duration", 1000)));
                    break;
            }
        });
    }
}

public sealed partial class EffectsView
{
    void MotionAction(object? sender, RoutedEventArgs e) => Change(() =>
    {
        if (sender is not Control { Tag: string command } || !vm.HasLayer)
            return;
        vm.Playing = false;
        switch (command)
        {
            case "begin":
            case "end":
            case "reset":
            case "mark":
            case "layerMark":
                vm.SetRange(command);
                break;
            case "all":
                vm.MarkAll();
                break;
            case "copy":
                vm.CopyKeys();
                break;
            case "paste":
                vm.PasteKeys();
                break;
            case "speed":
                Curves.Speed = !Curves.Speed;
                vm.Graph = true;
                Curves.InvalidateVisual();
                break;
            case "trajectory":
                Paths.Motion = !Paths.Motion;
                PathToggle.IsChecked = Paths.IsVisible = Paths.Motion;
                Paths.Refresh();
                if (Paths.Motion)
                    vm.Status = L.T("Drag position keys and Bézier handles");
                break;
            case "fade":
            case "rise":
            case "pop":
            case "spin":
            case "reveal":
                vm.Preset(command);
                break;
            default:
                vm.Batch(command);
                break;
        }
    });
}
