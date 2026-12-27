using System.Globalization;

namespace Quercus;

// QuercusNodeValue POD discriminants, distinct from input ValueType ordinals.
public enum ParameterKind { None, Integer, Float, Boolean, Rational, Color, Vector2, Vector3, Vector4, Combo, Text, Button }

internal static unsafe class ParameterValue
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Determine the numeric arity of a native parameter kind.</summary>
    private static int Length(ParameterKind kind) => kind switch
    {
        ParameterKind.Float => 1,
        ParameterKind.Vector2 => 2,
        ParameterKind.Vector3 => 3,
        ParameterKind.Vector4 or ParameterKind.Color => 4,
        _ => throw new ArgumentException("Unsupported parameter type")
    };

    /// <summary>Produce editable text from the tagged native value.</summary>
    internal static string Format(NodeValue value)
    {
        var kind = (ParameterKind)value.kind;
        if (kind is ParameterKind.Integer or ParameterKind.Combo) return value.num.ToString(Invariant);
        if (kind == ParameterKind.Boolean) return value.num == 0 ? "0" : "1";
        if (kind == ParameterKind.Rational) return FormattableString.Invariant($"{value.num}/{value.den}");
        var parts = new string[Length(kind)];
        for (int i = 0; i < parts.Length; i++) parts[i] = value.f[i].ToString("R", Invariant);
        return string.Join(" ", parts);
    }

    /// <summary>Extract only the numeric slots belonging to the declared kind.</summary>
    internal static double[] Components(NodeValue value)
    {
        var kind = (ParameterKind)value.kind;
        if (kind is ParameterKind.Integer or ParameterKind.Combo or ParameterKind.Boolean) return [value.num];
        if (kind == ParameterKind.Rational) return [(double)value.num / value.den];
        var parts = new double[Length(kind)];
        for (int i = 0; i < parts.Length; i++) parts[i] = value.f[i];
        return parts;
    }

    /// <summary>Check components against the corresponding per-channel limits.</summary>
    internal static void Validate(NodeValue value, double[]? minimum, double[]? maximum)
    {
        var numbers = Components(value);
        foreach (var bound in new[] { minimum, maximum })
            if (bound is { Length: > 1 } && bound.Length != numbers.Length)
                throw new InvalidDataException("Mismatched parameter bounds");
        for (int i = 0; i < numbers.Length; i++)
        {
            if (minimum is { Length: > 0 } && numbers[i] < minimum[minimum.Length == 1 ? 0 : i] ||
                maximum is { Length: > 0 } && numbers[i] > maximum[maximum.Length == 1 ? 0 : i])
                throw new ArgumentOutOfRangeException(nameof(value));
        }
    }

    /// <summary>Construct a tagged native value from editor text using the requested kind.</summary>
    internal static NodeValue Parse(ParameterKind kind, string text)
    {
        NodeValue value = new() { kind = (int)kind };
        switch (kind)
        {
            case ParameterKind.Integer:
            case ParameterKind.Combo:
                value.num = long.Parse(text, NumberStyles.Integer, Invariant);
                break;
            case ParameterKind.Boolean:
                value.num = text switch { "0" => 0, "1" => 1, _ => throw new FormatException("Expected 0 or 1") };
                break;
            case ParameterKind.Rational:
                string[] ratio = text.Split('/');
                if (ratio.Length != 2) throw new FormatException("Expected numerator/denominator");
                value.num = long.Parse(ratio[0], NumberStyles.Integer, Invariant);
                value.den = long.Parse(ratio[1], NumberStyles.Integer, Invariant);
                if (value.den <= 0 || value.num == long.MinValue) throw new FormatException("Invalid ratio");
                break;
            default:
                string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != Length(kind)) throw new FormatException("Wrong component count");
                for (int i = 0; i < parts.Length; i++)
                {
                    value.f[i] = double.Parse(parts[i], NumberStyles.Float, Invariant);
                    if (!double.IsFinite(value.f[i])) throw new FormatException("Expected a finite number");
                }
                break;
        }
        return value;
    }
}
