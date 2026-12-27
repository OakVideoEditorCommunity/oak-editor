using System.Globalization;
using Quercus;

namespace Oak.Application;

/// <summary>Exact nonnegative seconds entered as a fraction or decimal.</summary>
public static class FadeTime
{
    /// <summary>Convert fade input to rational duration before applying it to the clip.</summary>
    public static Rational Parse(string? text)
    {
        string s = text?.Trim() ?? "";
        var culture = CultureInfo.InvariantCulture;
        int slash = s.IndexOf('/');
        if (slash >= 0 && int.TryParse(s[..slash], NumberStyles.None, culture, out int n) &&
            int.TryParse(s[(slash + 1)..], NumberStyles.None, culture, out int d) && d > 0)
            return new(n, d);
        int dot = s.IndexOf('.');
        if (dot < 0 && int.TryParse(s, NumberStyles.None, culture, out int whole)) return new(whole, 1);
        if (dot >= 0 && s.Length - dot is >= 2 and <= 10 &&
            int.TryParse(s.Remove(dot, 1), NumberStyles.None, culture, out int units))
            return new(units, (int)Math.Pow(10, s.Length - dot - 1));
        throw new FormatException("0.5 · 1/2");
    }
}
