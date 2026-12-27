using System.Globalization;
using Quercus;

namespace Oak.Application;

/// <summary>Caption times are entered as elapsed time. Round once on the sequence
/// frame grid, including for fractional rates such as 30000/1001.</summary>
public static class CaptionClock
{
    /// <summary>Convert elapsed caption time to the nearest sequence frame, rejecting out-of-range fields
    /// and overflow.</summary>
    public static bool TryFrames(string? minutes, string? seconds, string? milliseconds, Rational rate, out int frames)
    {
        frames = 0;
        // Accept unsigned decimal digits only, regardless of the current UI culture.
        static bool Read(string? text, out int value) =>
            int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        if (rate.Numerator <= 0 || rate.Denominator <= 0 ||
            !Read(minutes, out int m) || !Read(seconds, out int s) || s >= 60 ||
            !Read(milliseconds, out int ms) || ms >= 1000) return false;
        // Round once after combining all three fields. Rounding seconds and milliseconds
        // separately can move the result by a frame at fractional rates.
        Int128 scale = (Int128)1000 * rate.Denominator;
        Int128 ticks = (m * 60_000L + s * 1000L + ms) * (Int128)rate.Numerator;
        Int128 rounded = (ticks + scale / 2) / scale;
        if (rounded > int.MaxValue) return false;
        frames = (int)rounded;
        return true;
    }

    /// <summary>Round the absolute frame time to milliseconds before splitting it so carries reach the
    /// minutes field.</summary>
    public static (long Minutes, int Seconds, int Milliseconds) Parts(int frames, Rational rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        if (rate.Numerator <= 0 || rate.Denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(rate));
        long ms = checked((long)(((Int128)frames * 1000 * rate.Denominator + rate.Numerator / 2) / rate.Numerator));
        return (ms / 60_000, (int)(ms / 1000 % 60), (int)(ms % 1000));
    }
}
