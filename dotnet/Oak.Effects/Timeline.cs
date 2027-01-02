using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace OakEffects;

// Each bar spans the layer's actual in/out points. The ruler and the keyframe
// markers share the same time-to-pixel mapping as hit testing.
public sealed partial class Timeline : Control
{
    internal const double Left = 218, Ruler = 46, Row = 32;
    static readonly IBrush Muted = Brush.Parse("#A1A8BC");
    static readonly IBrush CursorBrush = Brush.Parse("#F49BA7");
    static readonly Pen GridPen = new(Brush.Parse("#393939"));
    readonly Typeface font = new(FontFamily.Default);
    internal TimeViewport Viewport { get; } = new();
    internal double VisibleWidth => Math.Max(1, Bounds.Width - Left - 18);
    internal bool Dragging => IsPointerCaptured;
    bool IsPointerCaptured;
    double Span => VisibleWidth * Viewport.Zoom;
    double At(double fraction) => Left + Viewport.At(fraction) * VisibleWidth;
    double Fraction(double x) => Viewport.Time((x-Left)/VisibleWidth);
    record Lane(LayerRow Layer, ChannelSpec? Property,string? Label=null,int Mask=-1,int Effect=-1);
    internal Action<int,int>? InspectRow;
    // Selecting a layer must not insert a stack of channels under the pointer.
    readonly Dictionary<(string Scope,ulong Layer),HashSet<string>?> expanded = [];
    static (string,ulong) Token(Editor e,int row) => (e.GraphScope,Editor.NodeId(e.RowLayer(row)));
    internal void Filter(Editor e,IEnumerable<string> names,bool toggle=false)
    {
        var key=Token(e,e.Selection);
        var ids=names.ToHashSet();
        if (toggle && expanded.TryGetValue(key,out var existing))
        {
            var set=existing ?? e.AllSpecs.Select(s=>s.Id).ToHashSet();
            if (ids.IsSubsetOf(set)) set.ExceptWith(ids); else set.UnionWith(ids);
            ids=set;
        }
        expanded[key]=ids;
        InvalidateMeasure();
        InvalidateVisual();
    }
    internal bool IsExpanded(Editor e) => e.HasLayer && expanded.ContainsKey(Token(e,e.Selection));

    internal void SetExpanded(Editor e, bool show)
    {
        if (!e.HasLayer) return;
        var key=Token(e,e.Selection);
        if (show) expanded[key]=null; else expanded.Remove(key);
        InvalidateMeasure();
        InvalidateVisual();
    }

    internal int LayerAt(double y) => DataContext is Editor e && y >= Ruler
        ? Lanes(e).ElementAtOrDefault((int)((y-Ruler)/Row))?.Layer.Index ?? -1 : -1;
    internal int LaneCount(Editor e) => Lanes(e).Count();

    IEnumerable<Lane> Lanes(Editor e)
    {
        foreach (var row in e.Rows)
        {
            yield return new(row, null);
            if (!expanded.TryGetValue(Token(e,row.Index),out var filter) && Search.Length==0) continue;
            if (Search.Length>0) filter=null;
            var layer=e.RowLayer(row.Index);
            bool modified=filter?.Contains("@modified")==true;
            bool animated=e.AnimatedOnly || filter?.Contains("@animated")==true;
            foreach (var spec in e.RowSpecs(row.Index))
            {
                if (!Matches(L.T(spec.Name)) && !Matches(spec.Id)) continue;
                bool keys=e.RowKeys(row.Index,spec.Id)?.Count>0;
                if (animated && !keys) continue;
                if (modified && !keys && layer["expressions"]?[spec.Id]==null &&
                    (layer["base_values"]?[spec.Id] is not {} value || Editor.Scalar(value)==spec.Default)) continue;
                if (filter==null || modified || animated || filter.Contains(spec.Id) ||
                    filter.Contains("@effects") && spec.Id.StartsWith("fx:",StringComparison.Ordinal))
                    yield return new(row,spec);
            }
            if ((filter==null || modified || filter.Contains("@effects")) && !animated &&
                layer["effects"] is System.Text.Json.Nodes.JsonArray stack)
                for(int i=0;i<stack.Count;i++)
                {
                    var type=stack[i]!["type_id"]!.ToString();
                    var name=e.Effects.FirstOrDefault(n=>type.Equals(n,StringComparison.OrdinalIgnoreCase) ||
                        type.EndsWith("."+n,StringComparison.OrdinalIgnoreCase));
                    if (Matches(name==null ? type : e.EffectName(name))) yield return new(row,null,$"ƒ {i+1} · {(name==null ? type : e.EffectName(name))}",Effect:i);
                }
            if ((filter==null || modified || animated || filter.Contains("@mask")) &&
                layer["masks"] is System.Text.Json.Nodes.JsonArray masks)
                for(int i=0;i<masks.Count;i++)
                {
                    if (!Matches(L.T("Mask"))) continue;
                    var mask=masks[i]!;
                    if (animated && mask["keys"]?.AsArray().Count<=1) continue;
                    yield return new(row,null,$"{L.T("Mask")} {i+1}",i);
                    if (!animated && (modified || filter?.Contains("@details")==true))
                    {
                        yield return new(row,null,$"   {L.T("Feather · px")}  {mask["feather"] ?? 0}",i);
                        yield return new(row,null,$"   {L.T("Invert")}  {(mask["invert"]?.GetValue<bool>()==true?"✓":"—")}",i);
                    }
                }
        }
    }
    protected override Size MeasureOverride(Size available) =>
        new(0, Ruler + Row * (DataContext is Editor e ? LaneCount(e) : 0));
    internal Action? EditKeyValue;
    bool headClick;
    string? property;
    public void Reveal(Editor e)
    {
        if (!e.HasLayer) return;
        if (!IsExpanded(e)) SetExpanded(e,true);
        var i = Lanes(e).ToList().FindIndex(l => l.Layer.Index==e.Selection && l.Property?.Id == e.ActiveId);
        if (i >= 0)
            this.BringIntoView(new Rect(0, Ruler + i * Row, Left, Row));
    }
    public override void Render(DrawingContext dc)
    {
        if (DataContext is not Editor e)
            return;
        dc.FillRectangle(Brush.Parse("#222222"), Bounds.WithX(0).WithY(0));
        void Text(string text, double x, double y, IBrush color) =>
            dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 12, color), new Point(x, y));
        double At(double sec) => this.At(Math.Clamp(sec / e.Duration, 0, 1));
        var clip = new Rect(Left-6,0,Math.Max(0,Bounds.Width-Left+6),Bounds.Height);
        Text(L.T("Layer / property"), 18, 5, Muted);
        Text(L.T("Work area"), 18, 27, AreaGrip);
        var (first, end) = AreaFrames(e);
        Text($"{first} – {end - 1} f", 107, 27, Muted);
        using (dc.PushClip(clip))
        {
            int divisions = Math.Clamp((int)(VisibleWidth / 90), 2, 12);
            for (int i = 0; i <= divisions; i++)
            {
                double t = Viewport.Time((double)i / divisions) * e.Duration, x = At(t);
                dc.DrawLine(GridPen, new(x, 20), new(x, Bounds.Height));
                Text($"{t:0.##}s", x - (i == divisions ? 30 : 0), 4, Muted);
                if (i < divisions)
                    for (int j = 1; j < 5; j++)
                    {
                        var minor = x + VisibleWidth * j / divisions / 5;
                        dc.DrawLine(GridPen, new(minor, 23), new(minor, 29));
                    }
            }
            DrawWorkArea(dc, e);
            DrawCoverage(dc,e);
            foreach (double t in e.Markers())
                dc.DrawEllipse(Brushes.Gold, null, new(At(t), 24), 4, 4);
        }
        int line = 0;
        if (e.Rows.Count==0)
            Text(L.T("Add a layer to begin"), 20, 48, Muted);
        foreach (var lane in Lanes(e))
        {
            var row = lane.Layer;
            double y = Ruler + line++ * Row;
            if (lane.Label is {} label)
            {
                using (dc.PushClip(new Rect(24,y,Left-25,Row))) Text(label,27,y+8,Muted);
                if (lane.Mask>=0 && !label.StartsWith(" ",StringComparison.Ordinal))
                    foreach (var key in e.RowLayer(row.Index)["masks"]![lane.Mask]!["keys"]!.AsArray())
                    {
                        double maskX=At(row.Start+Editor.Seconds(key!["time"]!));
                        if (maskX>=Left && maskX<Bounds.Width) dc.DrawEllipse(row.Color,null,new Point(maskX,y+Row/2),5,5);
                    }
                continue;
            }
            if (lane.Property is { } prop)
            {
                bool selected = row.Index==e.Selection && prop.Id == e.ActiveId;
                if (selected)
                    dc.FillRectangle(Brush.Parse("#254B3E"), new Rect(0, y, Bounds.Width, Row));
                dc.DrawLine(GridPen, new(0, y), new(Bounds.Width, y));
                var channel = e.RowChannel(row.Index,prop);
                Text(channel.KeyIcon, 23, y + 8, row.Color);
                using (dc.PushClip(new Rect(45,y,105,Row))) Text(channel.Name, 47, y + 8, selected ? Brushes.White : Muted);
                if (!e.Playing)
                    using (dc.PushClip(new Rect(150, y, 66, Row)))
                        Text(channel.Value, 151, y + 8, row.Color);
                var keys = e.RowKeys(row.Index,prop.Id);
                if (keys == null)
                    continue;
                using var propertyClip = dc.PushClip(clip);
                double mid = y + Row / 2;
                if (keys.Count > 1)
                    dc.DrawLine(new Pen(row.Color, 1.25), new(At(row.Start + Editor.Seconds(keys[0]!["time"]!)), mid), new(At(row.Start + Editor.Seconds(keys[^1]!["time"]!)), mid));
                foreach (var key in keys)
                {
                    double t = row.Start + Editor.Seconds(key!["time"]!);
                    if (t < 0 || t > e.Duration)
                        continue;
                    double pos = At(t);
                    var brush = e.Marked.Contains((row.Index,prop.Id, Editor.Seconds(key["time"]!))) ? Brushes.Cyan : selected && Math.Round(t * e.Fps) == e.Frame ? Brushes.Gold : row.Color;
                    switch (key["mode"]?.ToString())
                    {
                        case "hold":
                            dc.FillRectangle(brush, new Rect(pos - 5, mid - 5, 10, 10));
                            break;
                        case "bezier":
                            dc.DrawEllipse(brush, null, new Point(pos, mid), 6, 6);
                            break;
                        default:
                            using (dc.PushTransform(Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(pos, mid)))
                                dc.FillRectangle(brush, new Rect(-4, -4, 8, 8));
                            break;
                    }
                }
                continue;
            }
            if (row.Index == e.Selection)
                dc.FillRectangle(Brush.Parse("#213E35"), new Rect(0, y, Bounds.Width, Row));
            dc.DrawLine(GridPen, new(0, y), new(Bounds.Width, y));
            var arrow = new Pen(Muted, 1.6);
            if (expanded.ContainsKey(Token(e,row.Index)))
            {
                dc.DrawLine(arrow, new(6,y+14), new(10,y+18));
                dc.DrawLine(arrow, new(10,y+18), new(14,y+14));
            }
            else
            {
                dc.DrawLine(arrow, new(8,y+12), new(12,y+16));
                dc.DrawLine(arrow, new(12,y+16), new(8,y+20));
            }
            dc.FillRectangle(row.Color, new Rect(21, y + 10, 4, 12));
            using (dc.PushClip(new Rect(30, y, Left - 44, Row)))
                Text((row.Locked?"🔒 ":"")+row.Name, 31, y + 8, Brushes.White);
            using var rowClip = dc.PushClip(clip);
            double x = At(row.Start), w = Math.Max(0, At(row.End) - x);
            using (dc.PushOpacity(row.Index == e.Selection ? 0.82 : 0.45))
                dc.DrawRectangle(row.Color, null, new Rect(x, y + 5, w, Row - 10), 4, 4);
            foreach (double marker in e.Markers(e.Layers[e.Layers.Count - 1 - row.Index]))
                dc.DrawEllipse(Brushes.Gold, null, new(At(row.Start + marker), y + 5), 4, 4);
            foreach (var k in row.Keys.Where(k => k >= 0 && k <= e.Duration))
            {
                using (dc.PushTransform(Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(At(k), y + Row / 2)))
                    dc.FillRectangle(e.Marked.Any(m => m.Row==row.Index && Math.Abs(row.Start + m.Time - k) < 1e-8)
                        ? Brushes.Cyan : Brushes.White, new Rect(-3, -3, 6, 6));
            }
        }
        using var headClip = dc.PushClip(clip);
        if (drag == "Box")
            dc.DrawRectangle(Brush.Parse("#3073C6A3"), new Pen(Brushes.Cyan), new Rect(boxStart, boxEnd).Normalize());
        else if (drag != null && !ResizingArea)
        {
            double pos = At(anchor + delta);
            dc.DrawLine(new Pen(Brushes.Cyan, 2), new(pos, 0), new(pos, Bounds.Height));
        }
        double head = At(e.Frame / e.Fps);
        dc.DrawLine(new Pen(CursorBrush, 1.5), new(head, 15), new(head, Bounds.Height));
        dc.DrawRectangle(CursorBrush, null, new Rect(head - 5, 14, 10, 13), 2, 2);
    }
    static readonly IBrush AreaGrip = Brush.Parse("#94D9BF"), AreaFill = Brush.Parse("#356F5C"),
        AreaTrack = Brush.Parse("#151A19");
    static readonly Pen GripLine = new(AreaTrack, 1.5);
    bool ResizingArea => drag is "AreaStart" or "AreaEnd";
    int areaFrame;

    (int First, int End) AreaFrames(Editor vm) =>
        (drag == "AreaStart" ? areaFrame : vm.LoopStart, drag == "AreaEnd" ? areaFrame : vm.LoopEnd);

    double AreaX(Editor vm, int frame) => At(frame == vm.Count ? 1 : frame / vm.Fps / vm.Duration);

    void DrawWorkArea(DrawingContext dc, Editor vm)
    {
        var (first, end) = AreaFrames(vm);
        double a = AreaX(vm, first), b = AreaX(vm, end);
        dc.FillRectangle(AreaTrack, new Rect(Left, 30, VisibleWidth, 15));
        dc.FillRectangle(AreaFill, new Rect(a, 31, Math.Max(0, b-a), 13));
        foreach (double x in new[] { a, b })
        {
            dc.DrawRectangle(AreaGrip, null, new Rect(x-5, 30, 10, 15), 2, 2);
            dc.DrawLine(GripLine, new(x, 33), new(x, 42));
        }
    }

    void UpdateArea(Editor vm, double x)
    {
        int offset = (int)Math.Round((x-origin) / Span * vm.Duration * vm.Fps);
        areaFrame = drag == "AreaStart" ? Math.Clamp(vm.LoopStart + offset, 0, vm.LoopEnd - 1)
            : Math.Clamp(vm.LoopEnd + offset, vm.LoopStart + 1, vm.Count);
        InvalidateVisual();
    }

    void Seek(double x)
    {
        if (DataContext is not Editor e)
            return;
        e.Playing = false;
        e.Frame = (int)Math.Round(Math.Clamp(Fraction(x), 0, 1) * e.Duration * e.Fps);
    }
    internal bool LayerSelected { get; private set; }
    string? drag; Point boxStart, boxEnd;
    double anchor, origin, delta;
    long version;
    int selection;
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (DataContext is not Editor editor)
            return;
        headClick=false;
        Focus();
        bool context = e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
        var p = e.GetPosition(this);
        int index = (int)Math.Floor((p.Y - Ruler) / Row);
        var lane = index < 0 ? null : Lanes(editor).ElementAtOrDefault(index);
        editor.Playing = false;
        LayerSelected = lane is { Property: null, Label:null };
        if (lane != null)
        {
            var marks = editor.Marked.ToArray();
            editor.SelectOnly(lane.Layer.Index);
            if (lane.Property!=null) editor.Marked.UnionWith(marks);
        }
        if (lane?.Label!=null)
        {
            editor.Marked.Clear();
            InspectRow?.Invoke(lane.Mask,lane.Effect);
            if (p.X>=Left) Seek(p.X);
            e.Handled=true;
            return;
        }
        if (LayerSelected && p.X < Left) editor.Marked.Clear();
        if (lane is { Property: null } && p.X < 28 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            SetExpanded(editor,!IsExpanded(editor));
            e.Handled = true;
            return;
        }
        property = lane?.Property?.Id;
        if (lane?.Property is { } spec)
        {
            editor.ChannelIndex = Array.FindIndex(editor.AllSpecs,s=>s.Id==spec.Id);
            if (p.X < Left)
            {
                if (!context && p.X < 43)
                    try
                    {
                        editor.ChangeChannel(editor.Channels.ElementAt(editor.ChannelIndex), true);
                    }
                    catch (Exception ex) { editor.Status = ex.Message; }
                return;
            }
        }
        if (!context && p.Y >= 30 && p.Y < Ruler && p.X >= Left-6 &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            double a = AreaX(editor, editor.LoopStart), b = AreaX(editor, editor.LoopEnd);
            if (e.ClickCount == 2)
            {
                editor.SetRange("reset");
                e.Handled = true;
                return;
            }
            if (Math.Min(Math.Abs(p.X-a), Math.Abs(p.X-b)) <= 7)
            {
                drag = Math.Abs(p.X-a) <= Math.Abs(p.X-b) ? "AreaStart" : "AreaEnd";
                origin = p.X;
                selection = editor.Selection;
                version = editor.Version;
                UpdateArea(editor, origin);
                IsPointerCaptured = true;
                GestureCapture.Start(this,e.Pointer);
                e.Handled = true;
                return;
            }
        }
        if (p.X < Left)
            return;
        var previousMarks = editor.Marked.ToArray();
        drag = null;
        if (lane != null)
        {
            var row = lane.Layer;
            double t = Fraction(p.X) * editor.Duration;
            double distance = 6 * editor.Duration / Span;
            var times = property == null ? row.Keys : editor.KeysOf(property)?.Select(k => row.Start + Editor.Seconds(k!["time"]!)).ToArray() ?? [];
            double key = times.DefaultIfEmpty(double.PositiveInfinity).MinBy(k => Math.Abs(k - t));
            bool edge = Math.Abs((p.Y - Ruler) % Row - Row / 2) > 5;
            bool left=e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
            bool onHead=left && e.KeyModifiers==KeyModifiers.None &&
                Math.Abs(p.X-At(editor.Frame/editor.Fps/editor.Duration))<=5;
            if ((!edge || onHead) && Math.Abs(key - t) <= distance)
            {
                LayerSelected = false;
                drag = "Key";
                anchor = key;
                if (property != null)
                {
                    var time = editor.KeysOf(property)!.Select(k => Editor.Seconds(k!["time"]!)).MinBy(t => Math.Abs(t + row.Start - key));
                    var mark = (editor.Selection,property, time);
                    bool extend = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0;
                    if (!extend && !editor.Marked.Contains(mark))
                        editor.Marked.Clear();
                    if (extend && !editor.Marked.Add(mark))
                    {
                        editor.Marked.Remove(mark);
                        InvalidateVisual();
                        return;
                    }
                    editor.Marked.Add(mark);
                    if (left && e.ClickCount==2)
                    {
                        drag=null;
                        editor.Frame=(int)Math.Round(key*editor.Fps);
                        EditKeyValue?.Invoke();
                        e.Handled=true;
                        return;
                    }
                }
                else
                    editor.MarkLayerKey(key,(e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0);
                InvalidateVisual();
            }
            else if (property != null)
            {
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    editor.Marked.Clear();
                drag = "Box";
                boxStart = boxEnd = p;
                headClick=onHead;
                if (left && e.ClickCount == 2)
                {
                    drag = null;
                    if (!onHead) Seek(p.X);
                    try
                    {
                        editor.KeyAtCursor(false,editor.ChannelIndex);
                    }
                    catch (Exception ex) { editor.Status = ex.Message; }
                    return;
                }
            }
            else if (Math.Abs(t - row.Start) <= distance)
            {
                drag = "In";
                anchor = row.Start;
            }
            else if (Math.Abs(t - row.End) <= distance)
            {
                drag = "Out";
                anchor = row.End;
            }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && t >= row.Start && t < row.End)
            {
                drag = "Move";
                anchor = row.Start;
            }
            version = editor.Version;
            selection = editor.Selection;
            origin = p.X;
            delta = 0;
        }
        if (context)
        {
            if (drag == "Key") editor.Frame = (int)Math.Round(anchor*editor.Fps);
            else { editor.Marked.Clear(); Seek(p.X); }
            drag = null;
            InvalidateVisual();
            return;
        }
        if (LayerSelected) editor.Marked.Clear();
        IsPointerCaptured = true;
        GestureCapture.Start(this,e.Pointer,() =>
        {
            if (editor.Version != version || editor.Selection != selection) return;
            editor.Marked.Clear();
            editor.Marked.UnionWith(previousMarks);
            editor.Status = "Ready";
            InvalidateVisual();
        });
        if (drag == null)
        {
            editor.Marked.Clear();
            Seek(p.X);
            InvalidateVisual();
        }
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured != this || DataContext is not Editor vm)
            return;
        if (drag == "Box")
        {
            boxEnd = e.GetPosition(this);
            InvalidateVisual();
            return;
        }
        double x = e.GetPosition(this).X;
        if (ResizingArea) { UpdateArea(vm, x); return; }
        if (drag == null)
        {
            Seek(x);
            return;
        }
        delta = Math.Round((x - origin) / Span * vm.Duration * vm.Fps) / vm.Fps;
        if (Magnetic && !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) delta=Snap(vm,delta);
        vm.Status = $"{L.T(drag)} · {anchor + delta:0.###} s";
        InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this)
            return;
        if (drag != null && DataContext is Editor vm && vm.Version == version && vm.Selection == selection)
        {
            try
            {
                if (ResizingArea)
                {
                    UpdateArea(vm, e.GetPosition(this).X);
                    var (first, end) = AreaFrames(vm);
                    vm.ResizeWorkArea(first, end);
                }
                else if (drag == "Box")
                {
                    var rect = new Rect(boxStart, e.GetPosition(this)).Normalize();
                    if (headClick && rect.Width<3 && rect.Height<3 && property==vm.ActiveId)
                        vm.KeyAtCursor(false,vm.ChannelIndex);
                    else if (rect.Width < 3)
                        Seek(boxStart.X);
                    else
                    {
                        int index = 0;
                        foreach (var lane in Lanes(vm))
                        {
                            double y = Ruler + Row * (index++ + 0.5);
                            if (lane.Property is not { } spec || vm.RowKeys(lane.Layer.Index,spec.Id) is not { } keys || vm.RowLayer(lane.Layer.Index)["expressions"]?[spec.Id] != null)
                                continue;
                            foreach (var key in keys)
                            {
                                double t = Editor.Seconds(key!["time"]!);
                                if (rect.Contains(new Point(At((lane.Layer.Start + t) / vm.Duration), y)))
                                    vm.Marked.Add((lane.Layer.Index,spec.Id, t));
                            }
                        }
                    }
                }
                else if (delta != 0 && drag == "Key" && property != null)
                    vm.Batch("move", delta);
                else if (delta != 0)
                    vm.Retime(drag, delta, anchor, property);
                if (drag == "Key")
                    vm.Frame = (int)Math.Round((anchor + delta) * vm.Fps);
                else if (delta == 0 && drag != "Box" && !ResizingArea)
                    Seek(e.GetPosition(this).X);
                vm.Status = "Ready";
            }
            catch (Exception ex) { vm.Status = ex.Message; }
        }
        e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        IsPointerCaptured = false;
        drag = null;
        InvalidateVisual();
    }
}
