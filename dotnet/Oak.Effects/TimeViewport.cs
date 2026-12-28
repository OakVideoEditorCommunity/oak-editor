using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Oak.Application;

namespace OakEffects;

// Normalized intervals keep the same portion of the composition visible when
// switching between tracks and the curve editor, resizing or undocking.
internal sealed class TimeViewport
{
    internal double Start { get; private set; }
    internal double Zoom { get; private set; } = 1;
    internal double At(double fraction) => (fraction - Start)*Zoom;
    internal double Time(double x) => Start + x/Zoom;

    internal void Scroll(TimelineWheel motion, double x, double width)
    {
        double anchor = Math.Clamp(x/width,0,1);
        double before = Time(anchor);
        Zoom = Math.Clamp(Zoom*Math.Pow(1.25,Math.Clamp(motion.Zoom,-4,4)),1,4096);
        Start = Math.Clamp(before - anchor/Zoom - motion.X*48/(width*Zoom),0,1-1/Zoom);
    }
}

public sealed partial class EffectsView
{
    void WireTimelineNavigation()
    {
        Curves.Viewport = Tracks.Viewport;
        TrackScroll.AddHandler(PointerWheelChangedEvent,ScrollTime,RoutingStrategies.Tunnel);
        Curves.AddHandler(PointerWheelChangedEvent,ScrollTime,RoutingStrategies.Tunnel);
    }

    void ScrollTime(object? sender,PointerWheelEventArgs e)
    {
        e.Handled = true;
        if (Tracks.Dragging || Curves.Dragging) return;
        var action = TimelineView.ScrollDelta(e.Delta,e.PlatformDeltaInfo.Unit,e.KeyModifiers);
        // A pure vertical wheel on some Wayland devices reports pixels.
        if (action.Zoom == 0 && action.X == 0 && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            action = new TimelineWheel(action.Y,0,0);
        if (sender == Curves)
            Tracks.Viewport.Scroll(action,e.GetPosition(Curves).X-CurveView.Left,Curves.W);
        else
        {
            TrackScroll.Offset = new Vector(0,Math.Clamp(TrackScroll.Offset.Y-action.Y*48,0,
                Math.Max(0,TrackScroll.Extent.Height-TrackScroll.Viewport.Height)));
            Tracks.Viewport.Scroll(action,e.GetPosition(Tracks).X-Timeline.Left,Tracks.VisibleWidth);
        }
        Tracks.InvalidateVisual();
        Curves.InvalidateVisual();
    }
}
