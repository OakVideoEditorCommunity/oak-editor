using Quercus;

namespace Oak.Application;

/// <summary>Nominal, non-drop HH:MM:SS:FF as in the Rust viewer.</summary>
public static class Timecode
{
    /// <summary>Format a signed frame index at nominal integer fps, keeping hours unbounded and avoiding
    /// drop-frame adjustments.</summary>
    public static string Format(long frame, Rational rate)
    {
        if (rate.Numerator <= 0 || rate.Denominator <= 0) throw new ArgumentException("Invalid frame rate");
        long fps = Math.Max(1, (long)(((Int128)rate.Numerator + rate.Denominator / 2) / rate.Denominator));
        Int128 n = Int128.Abs(frame);
        var seconds = n / fps;
        return FormattableString.Invariant($"{(frame < 0 ? "-" : "")}{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}:{n % fps:00}");
    }
}
