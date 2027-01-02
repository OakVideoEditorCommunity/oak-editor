using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Globalization;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    bool graph; public bool Graph
    {
        get => graph; set
        {
            graph = value;
            Notify(nameof(Graph));
        }
    }
    internal void AdjustCurve(int index, string part, double seconds, double value)
    {
        if (!SelectedChannel.Editable)
            return;
        Edit(ls =>
        {
            var keys = Curve(ls[Index]!,ActiveId);
            var key = keys[index]!;
            double TimeAt(int i) => Seconds(keys[i]!["time"]!);
            if (part == "key")
            {
                ValidateValue(ActiveId, value);
                if (index > 0 && seconds <= TimeAt(index - 1) || index + 1 < keys.Count && seconds >= TimeAt(index + 1))
                    throw new InvalidOperationException(L.T("Keys cannot cross"));
                key["time"] = Stamp(seconds);
                key["value"] = value;
            }
            else
            {
                bool incoming = part == "incoming";
                double t = TimeAt(index);
                double dt = incoming ? Math.Clamp(seconds, TimeAt(index - 1), t) : Math.Clamp(seconds, t, TimeAt(index + 1));
                key[part] = new JsonArray(dt - t, value - double.Parse(key["value"]!.ToString(), CultureInfo.InvariantCulture));
            }
        });
    }
}

// Graph coordinates are composition seconds and raw channel units.
// Quercus uses a quadratic segment for a single Bézier endpoint.
public sealed partial class CurveView : Control
{
    record Hit(int Index, string Part, Point P);
    readonly List<Hit> hits = [];
    Hit? drag;
    long version;
    int selection, channel;
    double start, low, high, span;
    internal TimeViewport Viewport { get; set; } = new();
    internal bool Dragging => drag != null;
    internal const double Left = 85, Top = 36;
    internal double W => Math.Max(1, Bounds.Width - Left - 26);
    double H => Math.Max(1, Bounds.Height - Top - 28);
    Point Map(double time, double v) => new(Left + Viewport.At(time/span)*W, Top + (high - v) * H / (high - low));
    double TimeAt(Point p) => Math.Clamp(Viewport.Time((p.X-Left)/W), 0, 1) * span;
    double ValueAt(Point p) => high - (p.Y - Top) / H * (high - low);
    static readonly IBrush Accent = Brush.Parse("#94DBBB"), Muted = Brush.Parse("#ACAFB6"), Pink = Brush.Parse("#FF8597");
    static readonly Pen Grid = new(Brush.Parse("#34363B"));
    public override void Render(DrawingContext dc)
    {
        hits.Clear();
        span = 0;
        dc.FillRectangle(Brush.Parse("#191B1E"), new Rect(Bounds.Size));
        if (!IsVisible || DataContext is not Editor vm || !vm.HasLayer)
            return;
        void Text(string text, double x, double y, IBrush ink) => dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 12, ink), new Point(x, y));
        var c = vm.SelectedChannel;
        var keys = vm.KeysOf(c.Spec.Id);
        if (keys == null || keys.Count == 0 || !c.Editable)
        {
            Text(L.T(c.Editable ? "Set a key to edit this curve" : "Controlled by an expression"), 24, 26, Muted);
            return;
        }
        start = vm.Rows[vm.Selection].Start;
        span = vm.Duration;
        bool Moving(int i, string part) => drag?.Index == i && drag.Part == part;
        double T(int i) => Moving(i, "key") ? TimeAt(cursor) : start + Editor.Seconds(keys[i]!["time"]!);
        double V(int i) => Moving(i, "key") ? ValueAt(cursor) : double.Parse(keys[i]!["value"]!.ToString(), CultureInfo.InvariantCulture);
        string Mode(int i) => keys[i]!["mode"]?.ToString() ?? "linear";
        double Offset(int i, string part, int n) => keys[i]![part]?[n] is { } v ? double.Parse(v.ToString(), CultureInfo.InvariantCulture) : 0;
        if (Speed)
        {
            DrawSpeed(dc, vm, keys, Text);
            return;
        }
        var extras=vm.Channels.Where(ch=>Overlay && ch.Spec.Id!=vm.ActiveId && vm.KeysOf(ch.Spec.Id)?.Count>0).ToArray();
        if (drag == null)
        {
            low = high = V(0);
            foreach(var ch in extras)
            foreach(var item in vm.KeysOf(ch.Spec.Id)!)
            {
                double v=Editor.Scalar(item!["value"])*ch.Spec.Factor/c.Spec.Factor;
                low=Math.Min(low,v);
                high=Math.Max(high,v);
            }
            for (int i = 0; i < keys.Count; i++)
            {
                void Include(double v)
                {
                    low = Math.Min(low, v);
                    high = Math.Max(high, v);
                }
                Include(V(i));
                if (Mode(i) != "bezier")
                    continue;
                if (i > 0)
                    Include(V(i) + Offset(i, "incoming", 1));
                if (i + 1 < keys.Count)
                    Include(V(i) + Offset(i, "outgoing", 1));
            }
            var pad = high == low ? Math.Max(1, Math.Abs(low) * .2) : (high - low) * .12;
            low -= pad;
            high += pad;
        }
        for (int i = 0; i <= 4; i++)
        {
            double v = low + (high - low) * i / 4;
            var p = Map(Viewport.Start*span, v);
            dc.DrawLine(Grid, p, Map(span, v));
            Text($"{v * c.Spec.Factor:0.###}", 14, p.Y - 8, Muted);
        }
        using var clip = dc.PushClip(new Rect(Left-6,0,W+32,Bounds.Height));
        int steps = Math.Clamp((int)(W / 100), 2, 12);
        for (int i = 0; i <= steps; i++)
        {
            var t = span * Viewport.Time((double)i/steps);
            var p = Map(t, high);
            dc.DrawLine(Grid, p, Map(t, low));
            Text($"{t:0.##}s", p.X - 10, 9, Muted);
        }
        for(int n=0;n<extras.Length;n++)
        {
            var ch=extras[n];
            var ink=inks[n%inks.Length];
            OverlayTrack(dc,vm.KeysOf(ch.Spec.Id)!,ch.Spec.Factor/c.Spec.Factor,ink);
            Text(ch.Name,Left+5,Top+16*n,ink);
        }
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(Map(0, V(0)), false);
            for (int i = 0; i < keys.Count; i++)
            {
                var p = Map(T(i), V(i));
                if (i == 0)
                    g.LineTo(p);
                else if (Mode(i - 1) == "hold")
                {
                    g.LineTo(Map(T(i), V(i - 1)));
                    g.LineTo(p);
                }
                else
                {
                    Point Handle(int j, string part)
                    {
                        var point = Moving(j, part) ? cursor : Map(Math.Min(T(i), Math.Max(T(i - 1), T(j) + Offset(j, part, 0))), V(j) + Offset(j, part, 1));
                        hits.Add(new(j, part, point));
                        dc.DrawLine(new Pen(Muted, 1), Map(T(j), V(j)), point);
                        return point;
                    }
                    bool a = Mode(i - 1) == "bezier", b = Mode(i) == "bezier";
                    if (a && b)
                        g.CubicBezierTo(Handle(i - 1, "outgoing"), Handle(i, "incoming"), p);
                    else if (a || b)
                        g.QuadraticBezierTo(a ? Handle(i - 1, "outgoing") : Handle(i, "incoming"), p);
                    else
                        g.LineTo(p);
                }
            }
            g.LineTo(Map(span, V(keys.Count - 1)));
            g.EndFigure(false);
        }
        dc.DrawGeometry(null, new Pen(Accent, 2), path);
        var head = Map(vm.Frame / vm.Fps, high);
        dc.DrawLine(new Pen(Pink, 1.5), head, new(head.X, Bounds.Height));
        for (int i = 0; i < keys.Count; i++)
            hits.Add(new(i, "key", Map(T(i), V(i))));
        foreach (var h in hits)
        {
            if (h.Part == "key")
                dc.DrawRectangle(Math.Round(T(h.Index) * vm.Fps) == vm.Frame ? Pink : Accent, new Pen(Brushes.Black), new Rect(h.P.X - 5, h.P.Y - 5, 10, 10), 2, 2);
            else
                dc.DrawEllipse(Brushes.White, null, h.P, 4, 4);
        }
        if (drag != null)
        {
            dc.DrawLine(new Pen(Pink), drag.P, cursor);
            dc.DrawEllipse(Pink, null, cursor, 5, 5);
            Text($"{TimeAt(cursor):0.###}s   {ValueAt(cursor) * c.Spec.Factor:0.###}", Math.Clamp(cursor.X + 8, 0, Math.Max(0, Bounds.Width - 150)), Math.Max(0, cursor.Y - 22), Pink);
        }
    }
    Point cursor;
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (DataContext is not Editor vm || !vm.HasLayer)
            return;
        Focus();
        vm.Playing = false;
        vm.Marked.Clear();
        cursor = e.GetPosition(this);
        drag = hits.LastOrDefault(h => ((Vector)(h.P - cursor)).Length < 9);
        if (drag == null)
        {
            if (span > 0)
                vm.Frame = (int)Math.Round(TimeAt(cursor) * vm.Fps);
            return;
        }
        if (vm.KeysOf(vm.ActiveId) is { } keys)
        {
            double local = Editor.Seconds(keys[drag.Index]!["time"]!);
            vm.Marked.Add((vm.Selection,vm.ActiveId,local));
            vm.Frame = (int)Math.Round((start+local)*vm.Fps);
        }
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { drag=null; return; }
        version = vm.Version;
        selection = vm.Selection;
        channel = vm.ChannelIndex;
        cursor = drag.P;
        GestureCapture.Start(this,e.Pointer);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (drag == null)
            return;
        cursor = e.GetPosition(this);
        if (DataContext is Editor vm && vm.KeysOf(vm.ActiveId) is { } track && drag.Index < track.Count)
        {
            int i = drag.Index;
            double X(int index) => Map(start + Editor.Seconds(track[index]!["time"]!), low).X;
            if (drag.Part == "incoming" && i > 0)
                cursor = cursor.WithX(Math.Clamp(cursor.X, X(i - 1), X(i)));
            else if (drag.Part == "outgoing" && i + 1 < track.Count)
                cursor = cursor.WithX(Math.Clamp(cursor.X, X(i), X(i + 1)));
        }
        InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (drag is not { } h || DataContext is not Editor vm)
            return;
        try
        {
            if (version != vm.Version || selection != vm.Selection || channel != vm.ChannelIndex)
                return;
            double t = TimeAt(cursor);
            if (h.Part == "key")
                t = Math.Min(vm.Count - 1, Math.Round(t * vm.Fps)) / vm.Fps;
            if (((Vector)(cursor - h.P)).Length > 2)
                if (Speed)
                    vm.SetSpeed(h.Index, h.Part, t - start, ValueAt(cursor));
                else
                    vm.AdjustCurve(h.Index, h.Part, t - start, ValueAt(cursor));
            if (h.Part == "key")
                vm.Frame = (int)Math.Round(t * vm.Fps);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
        finally { e.Pointer.Capture(null); }
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        drag = null;
        InvalidateVisual();
    }
}
