using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Oak.Application;
using Quercus;

internal sealed partial class Viewer
{
    private EffectHandles? handles;
    private Action<IReadOnlyDictionary<string, string>>? applyHandles;
    private Point[] handleMarkers = [];
    private int handleIndex;
    private Point handleOrigin;
    private long lastGuide;
    private IReadOnlyDictionary<string, string>? handleValues;

    /// <summary>Bind viewer handles to the selected node in sequence coordinates.</summary>
    internal void BeginHandles(Sequence target, ulong node, string kind, (int Width, int Height)? source, IReadOnlyDictionary<string, string> values,
        Action done, Action<IReadOnlyDictionary<string, string>> apply)
    {
        if (!CanBeginOverlay(target)) return;
        handleMarkers = [];
        handles = new EffectHandles(kind, target.Width, target.Height, values, source);
        handleValues = values;
        applyHandles = apply;
        background = Volatile.Read(ref image);
        sequence = target;
        OverlayEffect = node;
        exit = done;
        surface.Focusable = true;
        DrawGuides(handles);
    }

    /// <summary>Clear the drag owner before releasing pointer capture so capture loss cannot finish the
    /// drag twice.</summary>
    private void CancelHandleDrag()
    {
        if (pen == null) return;
        var pointer = pen;
        pen = null;
        pointer.Capture(null);
    }

    /// <summary>Undo the viewer scale to map pointer coordinates back to sequence pixels.</summary>
    private Point HandlePoint(PointerEventArgs e)
    {
        var p = e.GetPosition(plane);
        return new(p.X * sequence.Width / plane.Width, p.Y * sequence.Height / plane.Height);
    }

    /// <summary>Keep hit testing and captured drags on the same overlay even when the pointer leaves the
    /// image.</summary>
    private void AttachHandleInput(Border screen)
    {
        screen.PointerPressed += (_, e) =>
        {
            if (handles == null || pen != null || !HasOverlayCpuFrame() ||
                !e.GetCurrentPoint(screen).Properties.IsLeftButtonPressed) return;
            var p = HandlePoint(e);
            var bounds = plane.TranslatePoint(new Point(plane.Width, plane.Height), screen);
            var origin = plane.TranslatePoint(default, screen);
            if (origin == null || bounds == null) return;
            var size = bounds.Value - origin.Value;
            double best = 12 * 12;
            int hit = -1;
            for (int i = 0; i < handles.Points.Count; i++)
            {
                var (x, y) = handleMarkers.Length == handles.Points.Count ? handleMarkers[i] :
                    new Point(handles.Points[i].X,handles.Points[i].Y);
                double dx = (p.X - x) * size.X / sequence.Width;
                double dy = (p.Y - y) * size.Y / sequence.Height;
                double d = dx * dx + dy * dy;
                if (d <= best) { best = d; hit = i; }
            }
            if (hit < 0) return;
            screen.Focus();
            handleIndex = hit;
            handleOrigin = p;
            pen = e.Pointer;
            pen.Capture(screen);
            e.Handled = true;
        };
        screen.PointerMoved += (_, e) =>
        {
            if (handles == null || e.Pointer != pen) return;
            e.Handled = true;
            long now = Environment.TickCount64;
            if (now - lastGuide < 32) return;
            lastGuide = now;
            var delta = HandlePoint(e) - handleOrigin;
            var values = new Dictionary<string, string>(handleValues!);
            foreach (var pair in handles.Drag(handleIndex, delta.X, delta.Y)) values[pair.Key] = pair.Value;
            DrawGuides(handles.Repositioned(values));
        };
        screen.PointerReleased += (_, e) =>
        {
            if (handles == null || e.Pointer != pen) return;
            var delta = HandlePoint(e) - handleOrigin;
            var changes = handles.Drag(handleIndex, delta.X, delta.Y);
            CancelHandleDrag();
            e.Handled = true;
            if (changes.Count == 0) DrawGuides(handles);
            else applyHandles?.Invoke(changes);
        };
        screen.PointerCaptureLost += (_, e) =>
        {
            if (handles == null || pen != e.Pointer) return;
            pen = null;
            DrawGuides(handles);
        };
    }

    // Paint only the perimeter into a private display copy. The native video
    // surface covers Avalonia adorners. Never modify the paused source pixels.
    /// <summary>Paint editing guides on the CPU preview without changing the project’s effect
    /// graph.</summary>
    private void DrawGuides(EffectHandles shape)
    {
        if (background == null || !ValidOverlayCpuFrame(background)) return;
        var frame = background.Frame;
        var pixels = frame.Pixels.ToArray();
        int left = (frame.Width - width) / 2, top = (frame.Height - height) / 2;
        float white = frame.IsPq ? .50808f : 1f;
        var origin = plane.TranslatePoint(default, surface);
        var end = plane.TranslatePoint(new Point(plane.Width, plane.Height), surface);
        var logical = Math.Max(1, (end?.X ?? plane.Width) - (origin?.X ?? 0));
        int unit = Math.Clamp((int)Math.Round(width / logical), 1, 8);
        var points = shape.Points.Select(p => new Point(p.X * (width - 1) / sequence.Width,
            p.Y * (height - 1) / sequence.Height)).ToArray();
        var markers = OakEffects.EdgeHandles.Layout(points,new Rect(0,0,width-1,height-1),
            Math.Max(7*unit,7*width/logical));
        handleMarkers = markers.Select(m => new Point(m.X*sequence.Width/Math.Max(1,width-1),
            m.Y*sequence.Height/Math.Max(1,height-1))).ToArray();
        OakEffects.GuidePainter.Paint(pixels,frame.Width,left,top,width,height,white,unit,points,markers,shape.Closed);
        Volatile.Write(ref image, new Picture(++tag, frame with { Pixels = pixels }));
        plane.RequestFrame();
    }
}
