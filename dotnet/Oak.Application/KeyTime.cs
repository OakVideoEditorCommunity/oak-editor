using System.Globalization;
using Quercus;

namespace Oak.Application;

/// <summary>Exact nonnegative seconds as a long-range fraction or decimal.</summary>
public static class KeyTime
{
    private const int MaxFractionDigits = 9;
    private const string InvalidMessage =
        "Expected nonnegative seconds as an integer, fraction n/d, or decimal with at most 9 fractional digits.";

    private static readonly long[] PowersOfTen =
    {
        1L,
        10L,
        100L,
        1_000L,
        10_000L,
        100_000L,
        1_000_000L,
        10_000_000L,
        100_000_000L,
        1_000_000_000L,
    };

    /// <summary>Parse time input into an exact ratio before passing it to the engine.</summary>
    public static Rational Parse(string? text)
    {
        string s = text?.Trim() ?? "";

        int slash = s.IndexOf('/');
        if (slash >= 0)
        {
            if (slash == 0 || slash == s.Length - 1 ||
                s.IndexOf('/', slash + 1) >= 0 ||
                !TryParseNonNegativeLong(s[..slash], out long numerator) ||
                !TryParseNonNegativeLong(s[(slash + 1)..], out long denominator) ||
                denominator == 0)
            {
                throw new FormatException(InvalidMessage);
            }

            return new Rational(numerator, denominator);
        }

        int dot = s.IndexOf('.');
        if (dot >= 0)
        {
            string wholeText = s[..dot];
            string fractionText = s[(dot + 1)..];
            if (fractionText.Length == 0 || fractionText.Length > MaxFractionDigits ||
                s.IndexOf('.', dot + 1) >= 0)
            {
                throw new FormatException(InvalidMessage);
            }

            long whole = 0;
            if ((wholeText.Length > 0 && !TryParseNonNegativeLong(wholeText, out whole)) ||
                !TryParseNonNegativeLong(fractionText, out long fraction))
            {
                throw new FormatException(InvalidMessage);
            }

            long scale = PowersOfTen[fractionText.Length];
            long numerator;
            try
            {
                numerator = checked(whole * scale + fraction);
            }
            catch (OverflowException ex)
            {
                throw new FormatException(InvalidMessage, ex);
            }

            return new Rational(numerator, scale);
        }

        if (TryParseNonNegativeLong(s, out long seconds))
            return new Rational(seconds, 1);

        throw new FormatException(InvalidMessage);
    }

    /// <summary>Represent rational time for editing without first converting it to floating
    /// point.</summary>
    public static string Format(Rational value)
    {
        long numerator = value.Numerator;
        long denominator = value.Denominator;

        if (numerator == 0)
            return "0";
        if (denominator == 1)
            return numerator.ToString(CultureInfo.InvariantCulture);
        if (denominator != 0 && numerator % denominator == 0)
            return (numerator / denominator).ToString(CultureInfo.InvariantCulture);

        return numerator.ToString(CultureInfo.InvariantCulture) + "/" +
               denominator.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Reject signs and localized grouping in a nonnegative time component.</summary>
    private static bool TryParseNonNegativeLong(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
