using System.Globalization;
using Quercus;

namespace Oak.Application;

public static class FrameTime
{
    /// <summary>Rust accepts both multipliers and percentages. Accept a local
    /// decimal separator too, but never interpret a decimal as a thousands group.</summary>
    public static double ParseSpeed(string text, CultureInfo culture)
    {
        var number = text.AsSpan().Trim();
        bool percent = number.EndsWith("%", StringComparison.Ordinal);
        if (percent) number = number[..^1].TrimEnd();
        if (!double.TryParse(number, NumberStyles.Float, culture, out var value) &&
            !double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            throw new FormatException("Expected a multiplier or percentage");
        if (percent) value /= 100;
        if (!double.IsFinite(value) || value <= 1e-9) throw new ArgumentOutOfRangeException(nameof(text));
        return value;
    }

    /// <summary>Recover the rational frame rate shared by composition preview and the native encoder.</summary>
    public static Rational CompositionRate(double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0 || fps > 240) throw new ArgumentOutOfRangeException(nameof(fps));
        var (n, d) = Approximate(fps);
        if (n <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
        return new Rational(n, d);
    }

    /// <summary>Keep layer and keyframe boundaries on the encoder's rational frame grid.</summary>
    public static (int Numerator, int Denominator) CompositionTime(double seconds)
    {
        if (!double.IsFinite(seconds) || Math.Abs(seconds) > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        var (n, d) = Approximate(Math.Abs(seconds));
        return (Math.Sign(seconds) * n, d);
    }

    private static (int, int) Approximate(double target)
    {
        // Continued fractions recover the original sequence rate (e.g. 60000/1001)
        // without interpreting an explicit decimal rate such as 59.94 as NTSC.
        long a = 0, b = 1, c = 1, d = 0;
        for (double value = target; value <= int.MaxValue; value = 1 / (value - Math.Floor(value)))
        {
            long part = (long)value;
            long n = part * c + a, den = part * d + b;
            if (n > int.MaxValue || den > 1_000_000) break;
            (a, b, c, d) = (c, d, n, den);
            if (Math.Abs((double)c / d - target) <= Math.Max(1e-12, target * 4e-16)) break;
        }
        // At the native integer limits the last convergent can be less
        // accurate than a rounded timestamp at the largest usable scale.
        long scale = (long)Math.Min(1_000_000, int.MaxValue / Math.Max(1, target));
        long rounded = (long)Math.Round(target * scale);
        return Math.Abs((double)rounded / scale - target) < Math.Abs((double)c / d - target)
            ? ((int)rounded, (int)scale) : ((int)c, (int)d);
    }

    // Container ticks may be coarser than a frame boundary. Round at the
    // original video rate first, then cover that duration on the target grid.
    /// <summary>Recover the nearest whole native frame duration, with a one-frame minimum for positive
    /// footage.</summary>
    public static Rational SourceLength(Rational duration, Rational nativeRate)
    {
        if (!Positive(duration) || !Positive(nativeRate)) return default;
        var n = (Int128)duration.Numerator * nativeRate.Numerator;
        var d = (Int128)duration.Denominator * nativeRate.Denominator;
        long frames = Math.Max(1, checked((long)((n + d / 2) / d)));
        return new(checked(frames * nativeRate.Denominator), nativeRate.Numerator);
    }

    /// <summary>Count every frame touched by a positive duration, including a partially covered last
    /// frame.</summary>
    public static long Count(Rational duration, Rational rate)
    {
        if (!Positive(duration) || !Positive(rate)) return 0;
        var n = (Int128)duration.Numerator * rate.Numerator;
        var d = (Int128)duration.Denominator * rate.Denominator;
        return checked((long)((n + d - 1) / d));
    }

    // PlaceFootage uses the sequence grid for both media offset and duration.
    // Round the two boundaries independently, keeping the out point exclusive.
    /// <summary>Map a half-open source selection onto the sequence grid. The optional limit is in target
    /// frames.</summary>
    public static (long Offset, long Length) SourceRange(long first, long end, Rational source, Rational target, long sourceLength = long.MaxValue)
    {
        if (first < 0 || end <= first || sourceLength <= 0 || !Positive(source) || !Positive(target))
            throw new ArgumentException("Invalid source range");
        // Use the same ceiling rule at adjacent cuts so their mapped boundaries coincide.
        long Map(long frame) => Count(new(checked(frame * source.Denominator), source.Numerator), target);
        long offset = Map(first);
        long length = Math.Min(Map(end), sourceLength) - offset;
        if (length <= 0) throw new InvalidOperationException("No sequence frame in the marked range");
        return (offset, length);
    }

    // The sample just before a fractional frame boundary still belongs to
    // the previous frame. Resume at the first sample inside the target frame.
    /// <summary>Find the first 48 kHz audio frame at or after a video boundary.</summary>
    public static long FirstSample(long frame, Rational rate) =>
        Count(new(checked(frame * rate.Denominator), rate.Numerator), new(48000, 1));

    /// <summary>Require a usable positive ratio before taking a reciprocal or counting frames.</summary>
    private static bool Positive(Rational time) => time.Numerator > 0 && time.Denominator > 0;
}
