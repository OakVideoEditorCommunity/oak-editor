using Oak.Application;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Quercus;

internal sealed partial class Viewer
{
    private EditorSession.Overlay? overlay;
    private Border surface = null!;
    private Picture? background;
    private Action? exit, changed;
    private Sequence sequence;
    private IPointer? pen;
    private Point lastPoint;
    internal bool EditingOverlay => overlay != null || handles != null;
    internal bool DraggingOverlay => pen != null;
    internal ulong? OverlayEffect { get; private set; }
    internal event Action? OverlayIdle;

    /// <summary>Check that a CPU image can back the interactive overlay.</summary>
    private bool ValidOverlayCpuFrame(Picture picture)
    {
        var frame = picture.Frame;
        return frame.External == null && width > 0 && height > 0 && width <= frame.Width && height <= frame.Height &&
            frame.Pixels.Length % 4 == 0 && (long)frame.Width * frame.Height == frame.Pixels.Length / 4;
    }

    /// <summary>Determine whether the displayed frame has usable CPU pixels.</summary>
    private bool HasOverlayCpuFrame()
    {
        var picture = Volatile.Read(ref image);
        return picture != null && picture.Tag == tag && ValidOverlayCpuFrame(picture);
    }

    /// <summary>Check prerequisites for entering interactive editing.</summary>
    internal bool CanBeginOverlay(Sequence target) =>
        HasOverlayCpuFrame() && plane.IsVisible && target.Id == Id && views.SelectedIndex == 0;

    internal bool OverlayFrameMissing => !HasOverlayCpuFrame();

    /// <summary>Acquire the overlay session for the displayed clip.</summary>
    internal void BeginOverlay(EditorSession.Overlay control, Sequence target, Action done, Action onEdit, ulong effect)
    {
        overlay = control;
        try
        {
            if (!CanBeginOverlay(target) || Volatile.Read(ref image) is not { } current)
                throw new InvalidOperationException(Labels.NoOverlay);
            sequence = target;
            background = current;
            OverlayEffect = effect;
            exit = done;
            changed = onEdit;
            DrawOverlay();
            surface.Focusable = true;
            surface.Cursor = cross = new Cursor(StandardCursorType.Cross);
            surface.Focus();
            control.Focus(true);
        }
        catch { EndOverlay(); throw; }
    }

    /// <summary>Finish input before releasing the overlay session.</summary>
    internal void EndOverlay()
    {
        if (!EditingOverlay) return;
        if (overlay is { } control) ReleasePen(control);
        handles = null;
        handleValues = null;
        applyHandles = null;
        CancelHandleDrag();
        overlay?.Dispose();
        overlay = null;
        OverlayEffect = null;
        exit = changed = null;
        surface.Focusable = false;
        surface.Cursor = null;
        cross?.Dispose();
        cross = null;
        if (background != null)
        {
            Volatile.Write(ref image, background with { Tag = ++tag });
            background = null;
            plane.RequestFrame();
        }
    }

    private Cursor? cross;
    /// <summary>Deliver the final pen event at the last known position.</summary>
    private void ReleasePen(EditorSession.Overlay control)
    {
        if (pen != null)
        {
            control.Pen(lastPoint.X, lastPoint.Y, false, false);
            var pointer = pen;
            pen = null;
            pointer.Capture(null);
            document!.RecordOverlayEdit();
            changed?.Invoke();
        }
    }

    /// <summary>Forward idle updates while interaction is active.</summary>
    internal void IdleOverlay()
    {
        if (transport.Active == this || !HasOverlayCpuFrame()) EndOverlay();
        else if (overlay?.Idle() == true) RedrawOverlay();
        OverlayIdle?.Invoke();
    }

    /// <summary>Request a fresh overlay presentation.</summary>
    private void RedrawOverlay()
    {
        try { DrawOverlay(); }
        catch (Exception error) { EndOverlay(); report(error.Message); }
    }

    /// <summary>Composite the interactive layer over the displayed image.</summary>
    private void DrawOverlay()
    {
        if (overlay == null || background == null) return;
        if (!HasOverlayCpuFrame() || !ValidOverlayCpuFrame(background)) { EndOverlay(); return; }
        var layer = overlay.Draw(width, height, sequence.Width, sequence.Height,
            position * (double)rate.Denominator / rate.Numerator);
        Volatile.Write(ref image, new Picture(++tag, OverlayComposite.Apply(background.Frame, layer, width, height)));
        plane.RequestFrame();
    }

    /// <summary>Map pointer coordinates from the scaled plane to image pixels.</summary>
    private Point Local(PointerEventArgs e)
    {
        var p = e.GetPosition(plane);
        return new(p.X * width / plane.Width, p.Y * height / plane.Height);
    }

    /// <summary>Forward viewer gestures to the active overlay.</summary>
    private void AttachOverlayInput(Border screen)
    {
        surface = screen;
        AttachHandleInput(screen);
        screen.PointerPressed += (_, e) =>
        {
            if (overlay == null || !HasOverlayCpuFrame() || pen != null ||
                !e.GetCurrentPoint(screen).Properties.IsLeftButtonPressed) return;
            var p = Local(e);
            if (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height) return;
            screen.Focus();
            if (!screen.IsFocused || !overlay.Pen(p.X, p.Y, true, false)) return;
            pen = e.Pointer;
            lastPoint = p;
            pen.Capture(screen);
            e.Handled = true;
            document!.RecordOverlayEdit();
            RedrawOverlay();
        };
        screen.PointerMoved += (_, e) =>
        {
            if (!screen.IsFocused || overlay == null || !HasOverlayCpuFrame() || pen != null && pen != e.Pointer) return;
            var p = Local(e);
            if (pen == null && (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height)) return;
            lastPoint = p;
            if (overlay.Pen(p.X, p.Y, pen != null, true)) RedrawOverlay();
        };
        screen.PointerReleased += (_, e) =>
        {
            if (pen != e.Pointer || overlay == null) return;
            var p = Local(e);
            pen = null;
            e.Pointer.Capture(null);
            overlay.Pen(p.X, p.Y, false, false);
            document!.RecordOverlayEdit();
            changed?.Invoke();
            e.Handled = true;
            RedrawOverlay();
        };
        screen.PointerCaptureLost += (_, e) =>
        {
            if (pen != e.Pointer || overlay == null) return;
            pen = null;
            overlay.Pen(lastPoint.X, lastPoint.Y, false, false);
            document!.RecordOverlayEdit();
            changed?.Invoke();
        };
        screen.GotFocus += (_, _) =>
        {
            if (HasOverlayCpuFrame()) overlay?.Focus(true);
        };
        screen.LostFocus += (_, _) =>
        {
            if (overlay == null) return;
            ReleasePen(overlay);
            overlay.Focus(false);
        };
        screen.KeyDown += (_, e) =>
        {
            if (EditingOverlay && e.Key == Key.Escape)
            {
                e.Handled = true;
                var done = exit;
                EndOverlay();
                done?.Invoke();
                return;
            }
            OverlayKey(e, true);
        };
        screen.KeyUp += (_, e) => OverlayKey(e, false);
    }

    /// <summary>Translate keyboard input for the overlay session.</summary>
    private void OverlayKey(KeyEventArgs e, bool down)
    {
        if (overlay == null || !HasOverlayCpuFrame() || e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        string text = e.KeySymbol ?? "";
        int symbol = e.Key switch
        {
            Key.Left => 0xff51, Key.Up => 0xff52, Key.Right => 0xff53, Key.Down => 0xff54,
            Key.Delete => 0xffff, Key.Back => 0xff08, Key.Enter => 0xff0d,
            _ => text.Length == 1 && text[0] < 128 ? text[0] : 0
        };
        if (symbol == 0 || !overlay.Key(symbol, text, down)) return;
        e.Handled = true;
        document!.RecordOverlayEdit();
        changed?.Invoke();
        RedrawOverlay();
    }
}
