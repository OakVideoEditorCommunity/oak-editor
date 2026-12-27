using System.Globalization;

namespace Oak.Application;

/// <summary>Quercus stores a fraction of the sequence height and renders at
/// 72 points per 96 pixels. Display size is independent of desktop DPI.</summary>
public static class CaptionTypography
{
    /// <summary>Express a height-relative caption size as display points in the selected culture.</summary>
    public static string Points(double fraction, int height, CultureInfo culture)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (fraction is not (> 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(fraction));
        double pt = fraction * height * .75;
        return pt.ToString(pt < .001 ? "G6" : "0.###", culture);
    }

    /// <summary>Convert edited points back to a picture-height fraction, retaining the original on
    /// failure.</summary>
    public static bool TryFraction(string? text, double original, int height, CultureInfo culture, out double value)
    {
        value = original;
        if (height <= 0 || original is not (> 0 and <= 1)) return false;
        // A color-only edit must never quantize the existing font size.
        if (text?.Trim() == Points(original, height, culture)) return true;
        if (!double.TryParse(text, NumberStyles.Float, culture, out double points) &&
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out points))
            return false;
        double fraction = points / (height * .75);
        if (fraction is not (> 0 and <= 1)) return false;
        value = fraction;
        return true;
    }

    /// <summary>Convert a font-relative decoration to display pixels for the current raster.</summary>
    public static string EffectPixels(double size, double effect, int height, double emRatio,
        CultureInfo culture)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (size is not (> 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(size));
        if (effect is not (>= 0 and <= 2)) throw new ArgumentOutOfRangeException(nameof(effect));
        if (emRatio is not (> 0 and < double.PositiveInfinity))
            throw new ArgumentOutOfRangeException(nameof(emRatio));
        return Math.Ceiling(size * height * effect * emRatio).ToString("0", culture);
    }

    /// <summary>Map the pixel field back into caption style units using the current font size.</summary>
    public static bool TryEffect(string? text, double original, double size, int height, double emRatio,
        CultureInfo culture, out double value)
    {
        value = original;
        if (height <= 0 || size is not (> 0 and <= 1) || original is not (>= 0 and <= 2) ||
            emRatio is not (> 0 and < double.PositiveInfinity)) return false;
        // An unrelated edit must never quantize the existing stroke or glow.
        if (text?.Trim() == EffectPixels(size, original, height, emRatio, culture)) return true;
        if (!double.TryParse(text, NumberStyles.Float, culture, out double pixels) &&
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out pixels))
            return false;
        if (pixels is not (>= 0 and < double.PositiveInfinity)) return false;
        double scale = size * height * emRatio;
        double fraction = pixels / scale;
        if (pixels > 0 && Math.Ceiling(fraction * scale) > pixels)
            fraction = Math.BitDecrement(pixels) / scale;
        if (fraction is not (>= 0 and <= 2)) return false;
        value = fraction;
        return true;
    }

    public readonly record struct Family(string Name, bool Missing);

    /// <summary>Offer installed families without losing the project’s current font when it is unavailable
    /// locally.</summary>
    public static Family[] Families(IEnumerable<string> installed, string current)
    {
        var names = new SortedSet<string>(installed.Where(name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase);
        var choices = new List<Family> { new("", false) };
        if (current.Length != 0)
        {
            // Preserve original casing and spelling even if the OS resolves
            // this family under a slightly different name.
            if (names.Remove(current)) names.Add(current);
            else choices.Add(new(current, true));
        }
        choices.AddRange(names.Select(name => new Family(name, false)));
        return choices.ToArray();
    }
}
