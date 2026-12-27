namespace Oak.Application;

/// <summary>Map normalized wheel deltas to a single timeline gesture.
/// Only discrete wheel events need their vertical axis remapped by default.</summary>
public readonly record struct TimelineWheel(double X, double Y, double Zoom)
{
    /// <summary>Give zoom precedence over vertical scrolling and preserve both axes for unmodified smooth
    /// scrolling.</summary>
    public static TimelineWheel Resolve(double x, double y, bool discrete, bool control,
        bool alt, bool shift, bool meta)
    {
        double steps = y != 0 ? y : x;
        if (alt || meta) return new(0, 0, steps);
        if (control) return new(0, steps, 0);
        if (x == 0 && (discrete || shift)) return new(y, 0, 0);
        return new(x, y, 0);
    }
}
