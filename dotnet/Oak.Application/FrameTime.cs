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

    // Container ticks may be coarser than a frame boundary. Round at the
    // original video rate first, then cover that duration on the target grid.
    public static Rational SourceLength(Rational duration, Rational nativeRate)
    {
        if (!Positive(duration) || !Positive(nativeRate)) return default;
        var n = (Int128)duration.Numerator * nativeRate.Numerator;
        var d = (Int128)duration.Denominator * nativeRate.Denominator;
        long frames = Math.Max(1, checked((long)((n + d / 2) / d)));
        return new(checked(frames * nativeRate.Denominator), nativeRate.Numerator);
    }

    public static long Count(Rational duration, Rational rate)
    {
        if (!Positive(duration) || !Positive(rate)) return 0;
        var n = (Int128)duration.Numerator * rate.Numerator;
        var d = (Int128)duration.Denominator * rate.Denominator;
        return checked((long)((n + d - 1) / d));
    }

    // PlaceFootage uses the sequence grid for both media offset and duration.
    // Round the two boundaries independently, keeping the out point exclusive.
    public static (long Offset, long Length) SourceRange(long first, long end, Rational source, Rational target, long sourceLength = long.MaxValue)
    {
        if (first < 0 || end <= first || sourceLength <= 0 || !Positive(source) || !Positive(target))
            throw new ArgumentException("Invalid source range");
        long Map(long frame) => Count(new(checked(frame * source.Denominator), source.Numerator), target);
        long offset = Map(first);
        long length = Math.Min(Map(end), sourceLength) - offset;
        if (length <= 0) throw new InvalidOperationException("No sequence frame in the marked range");
        return (offset, length);
    }

    // The sample just before a fractional frame boundary still belongs to
    // the previous frame. Resume at the first sample inside the target frame.
    public static long FirstSample(long frame, Rational rate) =>
        Count(new(checked(frame * rate.Denominator), rate.Numerator), new(48000, 1));

    private static bool Positive(Rational time) => time.Numerator > 0 && time.Denominator > 0;
}
