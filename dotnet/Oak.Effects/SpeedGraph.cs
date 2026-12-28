using Avalonia;
using Avalonia.Media;
using Quercus;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    internal void SetSpeed(int i, string side, double time, double speed)
    {
        Edit(ls =>
        {
            var keys = Curve(ls[Index]!, ActiveId);
            var k = keys[i]!;
            var adjacent = keys[i + (side == "incoming" ? -1 : 1)]!;
            double t = Seconds(k["time"]!), gap = Seconds(adjacent["time"]!) - t;
            double dt = gap * Math.Clamp((time - t) / gap, 0.01, 0.99);
            k["mode"] = "bezier";
            k[side] = new JsonArray(dt, dt * speed);
        });
    }
}
public sealed partial class CurveView
{
    bool speed; internal bool Speed
    {
        get => speed; set
        {
            speed = value;
            cached = default;
        }
    }
    (long Version, int Selection, string Track, int Samples, double Start, double Zoom) cached;
    readonly List<(double Time, double? Speed)> velocities = [];
    void DrawSpeed(DrawingContext dc, Editor vm, JsonArray keys, Action<string, double, double, IBrush> text)
    {
        int steps = Math.Clamp((int)W / 3, 64, 512);
        var stamp = (vm.Version, vm.Selection, vm.ActiveId, steps, Viewport.Start, Viewport.Zoom);
        if (cached != stamp)
        {
            velocities.Clear();
            var tracks = new JsonObject { [vm.ActiveId] = keys.DeepClone() };
            var layer = new JsonObject { ["id"] = 1, ["source"] = "null", ["curves"] = tracks, ["start"] = vm.Selected!["start"]?.DeepClone() ?? new JsonArray(0, 1) };
            var doc = LayerFactory.Object(LayerFactory.Fields(("version", 1), ("root", LayerFactory.Fields(("size", new[] { 1, 1 }), ("duration", new[] { (int)Math.Ceiling(span), 1 }), ("layers", new[] { layer })))));
            using var scene = Composition.Load(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()));
            for (int i = 0; i < steps; i++)
            {
                double t = Viewport.Time((double)i/steps)*span;
                var (n, d) = Editor.Time(t);
                var v = JsonNode.Parse(scene.Velocities(n, d))![0]![vm.ActiveId]?.GetValue<double>();
                velocities.Add((t, v));
            }
            low = Math.Min(0, velocities.Min(p => p.Speed ?? 0));
            high = Math.Max(0, velocities.Max(p => p.Speed ?? 0));
            var pad = Math.Max(0.01, (high - low) * 0.2);
            low -= pad;
            high += pad;
            cached = stamp;
        }
        for (int i = 0; i < 5; i++)
        {
            double v = low + (high - low) * i / 4;
            var p = Map(Viewport.Start*span, v);
            dc.DrawLine(Grid, p, Map(span, v));
            text($"{v * vm.SelectedChannel.Spec.Factor:0.##}/s", 4, p.Y - 8, Muted);
        }
        using var clip = dc.PushClip(new Rect(Left-6,0,W+32,Bounds.Height));
        text(L.T("Drag a white handle to edit velocity"), Left, 6, Accent);
        Point? prev = null;
        var pen = new Pen(Accent, 2);
        foreach (var (t, v) in velocities)
        {
            if (v == null)
            {
                prev = null;
                continue;
            }
            var p = Map(t, v.Value);
            if (prev is { } q)
                dc.DrawLine(pen, q, p);
            prev = p;
        }
        for (int i = 0; i < keys.Count; i++)
        {
            var k = keys[i]!;
            double time = start + Editor.Seconds(k["time"]!);
            dc.DrawLine(Grid, Map(time, low), Map(time, high));
            text($"{time:0.##}s", Map(time, high).X, Top - 16, Muted);
            foreach (int dir in new[] { -1, 1 })
            {
                if (i + dir < 0 || i + dir >= keys.Count)
                    continue;
                var other = keys[i + dir]!;
                if ((dir < 0 ? other : k)["mode"]?.ToString() == "hold")
                    continue;
                var side = dir < 0 ? "incoming" : "outgoing";
                double dt = Editor.Seconds(other["time"]!) + start - time;
                double slope = (Editor.Scalar(other["value"]) - Editor.Scalar(k["value"])) / dt;
                dt /= 3;
                if (k["mode"]?.ToString() == "bezier" && k[side] is JsonArray h && Editor.Scalar(h[0]) != 0)
                {
                    dt = Editor.Scalar(h[0]);
                    slope = Editor.Scalar(h[1]) / dt;
                }
                var endpoint = Map(time, Math.Clamp(slope, low, high));
                var p = drag?.Index == i && drag.Part == side ? cursor : Map(time + dt, Math.Clamp(slope, low, high));
                dc.DrawLine(new Pen(Muted), endpoint, p);
                dc.DrawEllipse(Accent, null, endpoint, 3, 3);
                dc.DrawEllipse(Brushes.White, null, p, 4, 4);
                hits.Add(new(i, side, p));
            }
        }
        dc.DrawLine(new Pen(Pink), Map(vm.Frame / vm.Fps, low), Map(vm.Frame / vm.Fps, high));
    }
}
