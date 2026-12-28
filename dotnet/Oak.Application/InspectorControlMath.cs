using System.Globalization;

namespace Oak.Application;

public readonly record struct RgbaColor(double R, double G, double B, double A);
public readonly record struct WheelPosition(double Angle, double Radius);
public readonly record struct NumericSliderRange(double Minimum, double Maximum, double Step);

public static class InspectorColorMath
{
    private const double Neutral = .5;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Map angular hue and radial saturation to the wheel’s RGB sample.</summary>
    public static RgbaColor WheelToColor(double angle, double radius)
    {
        // Nonfinite angles have no valid hue; nonfinite radii clamp to neutral.
        if (!double.IsFinite(angle)) angle = 0;
        radius = Unit(radius);
        var rgb = HsvToRgb(angle, 1, 1);
        double dr = rgb.R - Neutral, dg = rgb.G - Neutral, db = rgb.B - Neutral;
        double largest = Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db)));
        double scale = largest > 1e-6 ? Neutral / largest : 0;
        return new(
            Math.Clamp(Neutral + radius * dr * scale, 0, 1),
            Math.Clamp(Neutral + radius * dg * scale, 0, 1),
            Math.Clamp(Neutral + radius * db * scale, 0, 1), 1);
    }

    /// <summary>Recover hue and saturation for positioning the picker on an existing color.</summary>
    public static WheelPosition ColorToWheel(RgbaColor color)
    {
        // Replace nonfinite channels with neutral before hue/radius arithmetic.
        double r = double.IsFinite(color.R) ? color.R : Neutral;
        double g = double.IsFinite(color.G) ? color.G : Neutral;
        double b = double.IsFinite(color.B) ? color.B : Neutral;
        double dr = r - Neutral, dg = g - Neutral, db = b - Neutral;
        double radius = Math.Clamp(Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db))) * 2, 0, 1);
        return radius < 1e-4 ? new(0, 0) : new(Hue(r, g, b), radius);
    }

    /// <summary>Resolve a pointer relative to the wheel’s center and usable radius.</summary>
    public static WheelPosition PointToWheel(double x, double y, double width, double height)
    {
        // Reject invalid geometry up front; Math.Min hides nonfinite extents.
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return new(0, 0);
        // Nonfinite coordinates cannot define a finite direction.
        if (!double.IsFinite(x) || !double.IsFinite(y)) return new(0, 0);
        double radiusPixels = Math.Min(width, height) * .5;
        if (radiusPixels <= 0) return new(0, 0);
        double dx = x - width * .5, dy = y - height * .5;
        double radius = Math.Clamp(Math.Sqrt(dx * dx + dy * dy) / radiusPixels, 0, 1);
        double angle = Math.Atan2(-dy, dx) * 180 / Math.PI;
        return new((angle % 360 + 360) % 360, radius);
    }

    /// <summary>Keep picker components in the unit interval and replace nonfinite input with
    /// zero.</summary>
    public static RgbaColor Clamp(RgbaColor color) => new(
        Unit(color.R), Unit(color.G), Unit(color.B), Unit(color.A));

    /// <summary>Parse the numeric color representation used by effect parameters.</summary>
    public static bool TryParseColor(string? text, out RgbaColor color)
    {
        color = default;
        string[] parts = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4) return false;
        Span<double> values = stackalloc double[4];
        for (int i = 0; i < values.Length; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, Invariant, out values[i]) ||
                !double.IsFinite(values[i])) return false;
        color = new(values[0], values[1], values[2], values[3]);
        return true;
    }

    /// <summary>Preserve round-trip component precision across UI cultures.</summary>
    public static string FormatColor(RgbaColor color) => string.Join(' ',
        color.R.ToString("R", Invariant), color.G.ToString("R", Invariant),
        color.B.ToString("R", Invariant), color.A.ToString("R", Invariant));

    /// <summary>Decode a hexadecimal swatch into normalized color components.</summary>
    public static bool TryParseHex(string? text, out RgbaColor color)
    {
        color = default;
        string input = (text ?? "").Trim();
        if ((input.Length != 7 && input.Length != 9) || input[0] != '#') return false;
        Span<byte> bytes = stackalloc byte[4];
        bytes[3] = 255;
        for (int i = 0; i < input.Length / 2; i++)
            // AllowHexSpecifier rejects surrounding whitespace inside each byte pair.
            if (!byte.TryParse(input.AsSpan(i * 2 + 1, 2), NumberStyles.AllowHexSpecifier, Invariant, out bytes[i]))
                return false;
        color = new(bytes[0] / 255d, bytes[1] / 255d, bytes[2] / 255d, bytes[3] / 255d);
        return true;
    }

    /// <summary>Quantize the swatch for hexadecimal display independently of the numeric editor.</summary>
    public static string FormatHex(RgbaColor color) => FormatHex(color,false);

    public static string FormatHex(RgbaColor color, bool includeAlpha)
    {
        byte r = Byte(color.R), g = Byte(color.G), b = Byte(color.B), a = Byte(color.A);
        return !includeAlpha && a == 255 ? $"#{r:X2}{g:X2}{b:X2}" : $"#{r:X2}{g:X2}{b:X2}{a:X2}";
    }

    /// <summary>Handle nonfinite values before clamping a color channel.</summary>
    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    /// <summary>Round a normalized channel to the nearest eight-bit code with half steps rounded
    /// up.</summary>
    private static byte Byte(double value) =>
        (byte)Math.Round(Unit(value) * 255, MidpointRounding.AwayFromZero);

    /// <summary>Derive the hue sector from the dominant RGB component.</summary>
    private static double Hue(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        if (delta < 1e-6) return 0;
        double hue = Math.Abs(max - r) < 1e-6 ? PositiveModulo((g - b) / delta, 6) :
            Math.Abs(max - g) < 1e-6 ? (b - r) / delta + 2 : (r - g) / delta + 4;
        return hue * 60;
    }

    /// <summary>Interpolate within the selected hue sector at the requested saturation and value.</summary>
    private static RgbaColor HsvToRgb(double hue, double saturation, double value)
    {
        double h = PositiveModulo(hue, 360) / 60;
        double c = value * saturation;
        double x = c * (1 - Math.Abs(PositiveModulo(h, 2) - 1));
        double m = value - c;
        (double r, double g, double b) = (int)h switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x)
        };
        return new(r + m, g + m, b + m, 1);
    }

    /// <summary>Wrap negative hue offsets onto the same cycle as positive angles.</summary>
    private static double PositiveModulo(double value, double modulus) => (value % modulus + modulus) % modulus;
}

public static class InspectorNumericMath
{
    /// <summary>Choose component captions from the field identity and arity without a loaded language
    /// pack.</summary>
    public static string[] ComponentLabels(string fieldId, int count, bool chinese) =>
        ComponentLabels(fieldId, count, chinese, null);

    /// <summary>Component labels localized through the language pack keys ui.component.*.</summary>
    public static string[] ComponentLabels(string fieldId, int count, bool chinese, LanguagePacks? packs)
    {
        // Resolve a component translation with a built-in bilingual fallback.
        string Label(string key, string zh, string en) =>
            packs?.Get($"ui.component.{key}", chinese ? zh : en) ?? (chinese ? zh : en);
        if (count == 4 && (fieldId.StartsWith("ocio_grading_primary_", StringComparison.Ordinal) ||
            fieldId.StartsWith("OCIO_NAMESPACE_grading_primary_", StringComparison.Ordinal)))
            return [Label("master", "总控", "Master"), Label("red", "红", "Red"),
                Label("green", "绿", "Green"), Label("blue", "蓝", "Blue")];
        if (count == 3 && fieldId is "wb_gain_in" or "luma_coefficients_in")
            return [Label("red", "红", "Red"), Label("green", "绿", "Green"), Label("blue", "蓝", "Blue")];
        if (count == 2 && fieldId is "size_in" or "resolution_in")
            return [Label("width", "宽度", "Width"), Label("height", "高度", "Height")];
        if (count == 2 || fieldId == "points_in") return new[] { "X", "Y", "Z", "W" }[..count];
        return Enumerable.Range(1, count).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
    }

    /// <summary>Select a usable slider domain for the field, leaving unsuitable values to numeric
    /// entry.</summary>
    public static NumericSliderRange? SliderRange(string fieldId, double value, double? minimum,
        double? maximum, bool integer, string type = "")
    {
        if (fieldId == "radius_in" || fieldId.EndsWith("_radius_in", StringComparison.Ordinal)) return null;
        if (Quercus.ParameterLimits.For(type, fieldId) is { } policy)
        {
            minimum = Math.Max(minimum ?? policy.Minimum, policy.Low);
            maximum = Math.Min(maximum ?? policy.Maximum, policy.High);
        }
        // Missing or sentinel bounds are not a display range. Retain the
        // numeric editor instead of inventing a huge interval or clipping it.
        if (minimum is not double low || maximum is not double high || !double.IsFinite(low) ||
            !double.IsFinite(high) || low >= high || high - low > 16384 ||
            value < low || value > high || !double.IsFinite(value)) return null;
        return Range(value, low, high, integer);
    }

    /// <summary>Derive a finite editing interval from the current value, optional bounds and integer
    /// constraint.</summary>
    public static NumericSliderRange Range(double value, double? minimum, double? maximum, bool integer)
    {
        minimum = minimum is { } boundLow && double.IsFinite(boundLow) ? boundLow : null;
        maximum = maximum is { } boundHigh && double.IsFinite(boundHigh) ? boundHigh : null;
        if (integer)
        {
            double a = minimum ?? -100000, b = maximum ?? 100000;
            (a, b) = (Math.Min(a, b), Math.Max(a, b));
            if (double.IsFinite(value))
            {
                a = Math.Min(a, value);
                b = Math.Max(b, value);
            }
            if (b <= a) return ExpandUp(a, 1);
            return new(a, b, 1);
        }
        if (minimum.HasValue && !maximum.HasValue)
        {
            double lo = minimum.Value;
            double v = double.IsFinite(value) ? Math.Max(value, lo) : lo;
            double span = v - lo;
            double step = span > 0 ? NiceGridStep(span) : 1;
            return ExpandUp(lo, step);
        }
        if (!minimum.HasValue && maximum.HasValue)
        {
            double hi = maximum.Value;
            double v = double.IsFinite(value) ? Math.Min(value, hi) : hi;
            double span = hi - v;
            double step = span > 0 ? NiceGridStep(span) : 1;
            var mirrored = ExpandUp(-hi, step);
            return new(-mirrored.Maximum, -mirrored.Minimum, mirrored.Step);
        }
        double first = minimum ?? -10000, second = maximum ?? 10000;
        double low = Math.Min(first, second), high = Math.Max(first, second);
        double width = high - low;
        // Halve overflowing spans before dividing so extreme symmetric bounds keep a finite step.
        double initialStep = double.IsFinite(width)
            ? Math.Max(width / 200, .001)
            : Math.Max(high * .5 / 100 - low * .5 / 100, .001);
        double distance = double.IsFinite(value) ? Math.Clamp(value, low, high) - low : 0;
        double gridStep;
        if (distance > 0 && double.IsFinite(distance))
        {
            double divisions = Math.Max(Math.Round(distance / initialStep), 1);
            gridStep = double.IsFinite(divisions) ? distance / divisions : initialStep;
        }
        else gridStep = initialStep;
        return new(low, high, gridStep);
    }

    // A slider needs a finite interval even when adding 200 steps rounds
    // back to its starting value. Only MaxValue has no finite successor.
    /// <summary>Expand a collapsed interval while accounting for the largest representable
    /// endpoint.</summary>
    private static NumericSliderRange ExpandUp(double low, double step)
    {
        if (low == double.MaxValue) return new(Math.BitDecrement(low), low, step);
        double upper = Math.Min(double.MaxValue, low + 200 * step);
        return new(low, Math.Max(upper, Math.BitIncrement(low)), step);
    }

    /// <summary>Choose readable grid spacing targeting about 25 divisions.</summary>
    private static double NiceGridStep(double span)
    {
        double target = span / 25;
        if (!double.IsFinite(target) || target <= 0) return 1;
        int exponent = (int)Math.Floor(Math.Log10(target));
        double? best = null;
        for (int k = -2; k <= 2; k++)
        foreach (double multiplier in new[] { 1d, 2d, 5d })
        {
            double step = ScaleByPow10(multiplier, exponent + k);
            if (!double.IsFinite(step) || step <= 0 || step < span / 100 || step > span / 8) continue;
            double steps = span / step;
            if (steps < 1 || Math.Abs(steps - Math.Round(steps)) > 1e-9 * Math.Max(Math.Abs(steps), 1)) continue;
            if (best is not { } previous ||
                Math.Abs(Math.Log(step / target)) < Math.Abs(Math.Log(previous / target))) best = step;
        }
        return best ?? span / Math.Max(Math.Round(span / target), 1);
    }

    /// <summary>Scale decimal grid spacing without requiring an unrepresentable power as an
    /// intermediate.</summary>
    private static double ScaleByPow10(double multiplier, int exponent)
    {
        double value = multiplier;
        if (exponent >= 0)
            for (int i = 0; i < exponent; i++) value *= 10;
        else
            for (int i = 0; i < -exponent; i++) value /= 10;
        return value;
    }
}
