using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Quercus;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    internal void MovePosition(double t, Point value, Point origin, string side)
    {
        Edit(ls =>
        {
            foreach (string id in new[] { "x", "y" })
            {
                var keys = Curve(ls[Index]!, id);
                double x = id == "x" ? value.X : value.Y;
                double old = id == "x" ? origin.X : origin.Y;
                int i = keys.TakeWhile(k => Seconds(k!["time"]!) < t - 1e-7).Count();
                if (i == keys.Count || Math.Abs(Seconds(keys[i]!["time"]!) - t) > 1e-7)
                {
                    keys.Insert(i, new JsonObject { ["time"] = Stamp(t), ["value"] = old, ["mode"] = "linear" });
                }
                var key = keys[i]!;
                if (side == "key")
                    key["value"] = x;
                else
                {
                    int j = i + (side == "incoming" ? -1 : 1);
                    if (j < 0 || j >= keys.Count)
                        continue;
                    double gap = Seconds(keys[j]!["time"]!) - t;
                    key["mode"] = "bezier";
                    key[side] = new JsonArray(gap / 3, x - old);
                }
            }
        });
    }
}
public sealed partial class PathCanvas
{
    internal bool Motion;
    sealed record PositionHandle(double Time, Point Origin, Matrix Matrix, Point P, string Side);
    readonly List<Point> trajectory = [];
    readonly List<PositionHandle> points = [];
    PositionHandle? moving;
    Point cursor;
    void BuildTrajectory(Editor vm, Composition scene)
    {
        if (layer!["expressions"]?["x"] != null || layer["expressions"]?["y"] != null)
        {
            vm.Status = L.T("Controlled by an expression");
            return;
        }
        var row = vm.Rows[vm.Selection];
        var times = new SortedSet<double>();
        foreach (var id in new[] { "x", "y" })
            if (vm.KeysOf(id) is { } keys)
                foreach (var k in keys)
                    times.Add(Editor.Seconds(k!["time"]!));
        if (times.Count == 0)
            times.Add(vm.LocalTime);
        var samples = new SortedSet<double>(times);
        double first = Math.Max(-row.Start, times.Min), last = Math.Min(vm.Duration - row.Start, times.Max);
        for (int i = 0; i < 120 && last > first; i++)
            samples.Add(first + (last - first) * i / 120);
        double scale = Math.Min(Bounds.Width / vm.Width, Bounds.Height / vm.Height);
        var view = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - scale * vm.Width) / 2, (Bounds.Height - scale * vm.Height) / 2);
        int parent = layer["parent"] is { } idNode ? vm.Layers.ToList().FindIndex(l => l!["id"]!.ToString() == idNode.ToString()) : -1;
        foreach (double t in samples)
        {
            if (t + row.Start < 0 || t + row.Start >= vm.Duration)
                continue;
            var (n, d) = Editor.Time(t + row.Start);
            var props = JsonNode.Parse(scene.Properties(n, d))![vm.Index]!;
            var origin = new Point(Number(props["x"]), Number(props["y"]));
            var transform = view;
            if (parent >= 0)
            {
                var m = JsonNode.Parse(scene.Transforms(n, d))![parent]![1]!;
                transform = new Matrix(Number(m[0]![0]), Number(m[1]![0]), Number(m[0]![1]), Number(m[1]![1]), Number(m[0]![2]), Number(m[1]![2])) * view;
            }
            trajectory.Add(transform.Transform(origin));
            if (!times.Contains(t) || !transform.HasInverse)
                continue;
            points.Add(new(t, origin, transform, trajectory[^1], "key"));
            foreach (var side in new[] { "incoming", "outgoing" })
            {
                double Delta(string id)
                {
                    var k = vm.KeysOf(id)?.FirstOrDefault(k => Editor.Seconds(k!["time"]!) == t);
                    return k?["mode"]?.ToString() == "bezier" ? Editor.Scalar(k[side]?[1]) : 0;
                }
                var v = new Vector(Delta("x"), Delta("y"));
                if (v.Length > 0)
                    points.Add(new(t, origin, transform, transform.Transform(origin + v), side));
            }
        }
    }
    Point[] MotionMarkers() => EdgeHandles.Layout(points.Select(h=>h.P).ToArray(),new Rect(Bounds.Size));
    void DrawTrajectory(DrawingContext dc)
    {
        for (int i = 1; i < trajectory.Count; i++)
            dc.DrawLine(Line, trajectory[i - 1], trajectory[i]);
        var markers = MotionMarkers();
        for (int i=0;i<points.Count;i++)
        {
            var h = points[i];
            if (h.Side != "key")
                dc.DrawLine(Arm, h.Matrix.Transform(h.Origin), h.P);
            dc.DrawEllipse(h.Side == "key" ? Brushes.Cyan : Brushes.Orange, null, markers[i], 4, 4);
        }
        if (moving != null)
        {
            dc.DrawLine(Arm, moving.P, cursor);
            dc.DrawEllipse(Brushes.White, null, cursor, 5, 5);
        }
    }
    bool BeginPosition(Point p, KeyModifiers modifiers)
    {
        var markers = MotionMarkers();
        if (markers.Length == 0) return false;
        int index = Enumerable.Range(0,markers.Length).MinBy(i=>((Vector)(p-markers[i])).Length);
        if (((Vector)(p-markers[index])).Length >= 9) return false;
        moving = points[index];
        cursor = moving.P;
        grabOffset = (Vector)(cursor-p);
        if (moving is { Side: "key" })
            moving = moving with
            {
                Side = modifiers.HasFlag(KeyModifiers.Shift) ? "outgoing" : modifiers.HasFlag(KeyModifiers.Alt) ? "incoming" : "key"
            };
        return moving != null;
    }
    void CommitPosition()
    {
        if (moving is not { } h || DataContext is not Editor vm)
            return;
        moving = null;
        if (version != vm.Version || selection != vm.Selection || frame != vm.Frame)
            return;
        try
        {
            if (((Vector)(cursor - h.P)).Length > 1)
                vm.MovePosition(h.Time, h.Matrix.Invert().Transform(cursor), h.Origin, h.Side);
            vm.Frame = (int)Math.Round((h.Time + vm.Rows[vm.Selection].Start) * vm.Fps);
        }
        catch (Exception ex) { vm.Status = ex.Message; Refresh(); }
    }
}
