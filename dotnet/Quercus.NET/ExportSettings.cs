namespace Quercus;

/// <summary>Time bounds are in sequence seconds. The out point is exclusive.</summary>
public sealed record ExportSettings(bool IncludeAudio = true, int AacKbps = 192,
    (Rational Start, Rational End)? Range = null)
{
    public AudioEncoding? AudioCodec { get; init; }

    /// <summary>Resolve the export interval against the available sequence duration.</summary>
    public Rational Duration(Rational length)
    {
        if (length.Numerator <= 0 || length.Denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        if (Range is not { } range) return length;
        var (a, b) = range;
        if (a.Denominator <= 0 || b.Denominator <= 0 || a.Numerator < 0 ||
            (Int128)b.Numerator * length.Denominator > (Int128)length.Numerator * b.Denominator)
            throw new ArgumentOutOfRangeException(nameof(Range));
        Int128 n = (Int128)b.Numerator * a.Denominator - (Int128)a.Numerator * b.Denominator;
        if (n <= 0) throw new ArgumentOutOfRangeException(nameof(Range));
        Int128 d = (Int128)a.Denominator * b.Denominator;
        Int128 gcd = n, divisor = d;
        while (divisor != 0) (gcd, divisor) = (divisor, gcd % divisor);
        return new(checked((long)(n / gcd)), checked((long)(d / gcd)));
    }
}
