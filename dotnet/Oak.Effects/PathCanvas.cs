using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Quercus;
using System.Text;
using System.Text.Json.Nodes;

namespace OakEffects;

// Matrices come from Quercus after expression evaluation and parenting.
// Only the viewport and the local shape transform belong to the editor.
public sealed partial class PathCanvas : Control
{
    sealed record Outline(JsonObject Path, JsonArray Points, Matrix Transform, bool Closed, double Time);
    sealed record Handle(Outline Shape, int Vertex, int Offset);
    readonly List<Outline> outlines = [];
    static readonly Pen Line = new(Brushes.Cyan, 1.5);
    static readonly Pen Arm = new(Brushes.Orange, 1);
    Handle? active;
    JsonNode? layer;
    long version;
    int selection, frame;
    static double Number(JsonNode? node) => node!.AsValue().TryGetValue<double>(out var d) ? d : double.Parse(node.ToString(), System.Globalization.CultureInfo.InvariantCulture);
    static Point At(JsonNode v, int offset) => new(Number(v[offset]), Number(v[offset + 1]));
    static Point Position(Handle h)
    {
        var v = h.Shape.Points[h.Vertex]!;
        var p = At(v, 0);
        if (h.Offset != 0)
            p += (Vector)At(v, h.Offset);
        return h.Shape.Transform.Transform(p);
    }
    internal static JsonArray PointsAt(JsonArray keys, double local)
    {
        int next = 0;
        while (next < keys.Count && Editor.Seconds(keys[next]!["time"]!) <= local)
            next++;
        var left = keys[Math.Max(0, next - 1)]!;
        var right = keys[Math.Min(keys.Count - 1, next)]!;
        var points = left["vertices"]!.DeepClone().AsArray();
        if (left != right)
        {
            double t = Editor.Seconds(left["time"]!);
            double f = (local - t) / (Editor.Seconds(right["time"]!) - t);
            for (int i = 0; i < points.Count; i++)
                for (int j = 0; j < 6; j++)
                    points[i]![j] = (1 - f) * Number(points[i]![j]) + f * Number(right["vertices"]![i]![j]);
        }
        return points;
    }
    public void Refresh()
    {
        active = null;
        layerScreen=null;
        penPoints=null;
        trajectory.Clear();
        points.Clear();
        moving = null;
        outlines.Clear();
        InvalidateVisual();
        if (!IsVisible || DataContext is not Editor vm || vm.Playing || vm.Selected is null || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        try
        {
            layer = vm.Selected.DeepClone();
            version = vm.Version;
            selection = vm.Selection;
            frame = vm.Frame;
            var start = vm.Rows[selection].Start;
            if (frame / vm.Fps < start || frame / vm.Fps >= vm.Rows[selection].End)
                return;
            var local = frame / vm.Fps - start;
            var (n, d) = Editor.Time(frame / vm.Fps);
            using var scene = Composition.Load(Encoding.UTF8.GetBytes(vm.Json));
            if (Motion)
            {
                BuildTrajectory(vm, scene);
                return;
            }
            var transforms = JsonNode.Parse(scene.Transforms(n, d))!;
            var m = transforms[vm.Index]![1]!;
            var world = new Matrix(Number(m[0]![0]), Number(m[1]![0]), Number(m[0]![1]), Number(m[1]![1]), Number(m[0]![2]), Number(m[1]![2]));
            var div = (int)vm.Divider;
            double w = Math.Ceiling(vm.Width / (double)div), h = Math.Ceiling(vm.Height / (double)div);
            var scale = Math.Min(Bounds.Width / w, Bounds.Height / h);
            var screen = world * Matrix.CreateScale(scale / div, scale / div) * Matrix.CreateTranslation((Bounds.Width - w * scale) / 2, (Bounds.Height - h * scale) / 2);
            if (screen.HasInverse) layerScreen=screen;
            void Add(JsonNode contour, Matrix matrix)
            {
                if (!matrix.HasInverse)
                    return;
                var keys = contour["keys"]!.AsArray();
                var points = PointsAt(keys, local);
                outlines.Add(new(contour.AsObject(), points, matrix, contour["closed"]?.GetValue<bool>() ?? true, local));
            }
            if (layer["source"] is JsonObject source && source["vector"]?["shapes"] is JsonArray shapes)
                foreach (var shape in shapes)
                {
                    var tr = ShapeMatrix(shape!);
                    foreach (var contour in shape!["contours"]!.AsArray())
                        Add(contour!, tr * screen);
                }
            if (layer["masks"] is JsonArray masks)
                if (vm.MaskIndex >= 0 && vm.MaskIndex < masks.Count)
                    Add(masks[vm.MaskIndex]!, screen);
        }
        catch (Exception ex) { outlines.Clear(); vm.Status = ex.Message; }
    }
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Refresh();
    }
    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (penPoints!=null)
            for(int i=0;i<penPoints.Count;i++)
            {
                if (i>0) dc.DrawLine(Line,penPoints[i-1],penPoints[i]);
                dc.DrawEllipse(Brushes.Black,Line,penPoints[i],i==0?6:4,i==0?6:4);
            }
        if (Motion)
        {
            DrawTrajectory(dc);
            return;
        }
        foreach (var shape in outlines)
        {
            Point P(int i, int o = 0) => Position(new(shape, i, o));
            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                ctx.BeginFigure(P(0), false);
                for (int i = 1; i < shape.Points.Count + (shape.Closed ? 1 : 0); i++)
                {
                    int j = i % shape.Points.Count;
                    ctx.CubicBezierTo(P(i - 1, 4), P(j, 2), P(j));
                }
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null, Line, path);
            for (int i = 0; i < shape.Points.Count; i++)
            {
                dc.DrawLine(Arm,P(i),P(i,2));
                dc.DrawLine(Arm,P(i),P(i,4));
            }
        }
        foreach (var (handle,marker) in PathMarkers())
        {
            if (handle.Offset==0) dc.DrawEllipse(Brushes.MidnightBlue, Line, marker, 4, 4);
            else dc.DrawEllipse(Brushes.Orange, null, marker, 3, 3);
            if (marker != Position(handle)) dc.DrawEllipse(Brushes.White,null,marker,2,2);
        }
    }

    Vector grabOffset;
    IEnumerable<(Handle Handle, Point Marker)> PathMarkers()
    {
        var controls = new List<Handle>();
        foreach (var shape in outlines)
            for (int i=0;i<shape.Points.Count;i++)
            {
                controls.Add(new(shape,i,0));
                var v = shape.Points[i]!;
                if (At(v,2) != default) controls.Add(new(shape,i,2));
                if (At(v,4) != default) controls.Add(new(shape,i,4));
            }
        var markers = EdgeHandles.Layout(controls.Select(Position).ToArray(),new Rect(Bounds.Size));
        for (int i=0;i<controls.Count;i++) yield return (controls[i],markers[i]);
    }

    internal bool Begin(Point p, KeyModifiers modifiers)
    {
        if (Motion) return BeginPosition(p, modifiers);
        double best = 7;
        active = null;
        foreach (var (handle,marker) in PathMarkers())
        {
            double distance = ((Vector)(marker-p)).Length;
            if (distance > best) continue;
            best = distance;
            active = handle.Offset != 0 ? handle : handle with
            {
                Offset = modifiers.HasFlag(KeyModifiers.Shift) ? 4 : modifiers.HasFlag(KeyModifiers.Alt) ? 2 : 0
            };
            grabOffset = (Vector)(Position(handle)-p);
        }
        return active != null;
    }
    internal void Move(Point p)
    {
        p += grabOffset;
        if (Motion)
        {
            cursor = p;
            InvalidateVisual();
            return;
        }
        if (active is not { } a)
            return;
        var v = a.Shape.Points[a.Vertex]!;
        var pos = a.Shape.Transform.Invert().Transform(p);
        if (SnapPixels) pos=new(Math.Round(pos.X),Math.Round(pos.Y));
        if (a.Offset != 0)
            pos -= (Vector)At(v, 0);
        v[a.Offset] = pos.X;
        v[a.Offset + 1] = pos.Y;
        InvalidateVisual();
    }
    internal void Commit()
    {
        if (Motion)
        {
            CommitPosition();
            return;
        }
        if (active is not { } a || DataContext is not Editor vm)
            return;
        active = null;
        if (version != vm.Version || selection != vm.Selection || frame != vm.Frame)
            return;
        var keys = a.Shape.Path["keys"]!.AsArray();
        var key = keys.Count == 1 ? keys[0] : keys.FirstOrDefault(k => Math.Abs(Editor.Seconds(k!["time"]!) - a.Shape.Time) < 1e-6);
        if (key == null)
        {
            var (n, d) = Editor.Time(a.Shape.Time);
            key = LayerFactory.Object(LayerFactory.Fields(("time", new[] { n, d })));
            keys.Insert(keys.TakeWhile(k => Editor.Seconds(k!["time"]!) < a.Shape.Time).Count(), key);
        }
        key["vertices"] = a.Shape.Points;
        try
        {
            vm.Edit(ls => ls[vm.Index] = layer!.DeepClone());
        }
        catch (Exception ex) { vm.Status = ex.Message; Refresh(); }
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (PenPress(e)) {e.Handled=true;return;}
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (!Motion && (e.ClickCount == 2 || e.KeyModifiers.HasFlag(KeyModifiers.Control)) &&
            InsertMaskPoint(e.GetPosition(this)))
        {
            e.Handled = true;
            return;
        }
        if (Begin(e.GetPosition(this), e.KeyModifiers))
            GestureCapture.Start(this,e.Pointer);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured == this)
            Move(e.GetPosition(this));
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this)
            return;
        Commit();
        e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (active != null || moving != null)
            Refresh();
    }
}
