using System;
using System.Globalization;
using System.IO;
using Xunit;

namespace Quercus;

public class ParameterVectorTests
{
    public static TheoryData<ParameterKind, string, double[], string> ValidVectorCases => new()
    {
        { ParameterKind.Vector2, "1 2", new double[] { 1, 2 }, "1 2" },
        { ParameterKind.Vector2, "-1.5 0.25", new double[] { -1.5, 0.25 }, "-1.5 0.25" },
        { ParameterKind.Vector3, "-1 0 1.5", new double[] { -1, 0, 1.5 }, "-1 0 1.5" },
        { ParameterKind.Vector3, "0.1 0.2 0.3", new double[] { 0.1, 0.2, 0.3 }, "0.1 0.2 0.3" },
        { ParameterKind.Vector4, "0 0 0 0", new double[] { 0, 0, 0, 0 }, "0 0 0 0" },
        { ParameterKind.Vector4, "-3.5 4.25 -0.125 10", new double[] { -3.5, 4.25, -0.125, 10 }, "-3.5 4.25 -0.125 10" },
        { ParameterKind.Vector2, "1e-3 2E2", new double[] { 0.001, 200 }, "0.001 200" },
    };

    /// <summary>Preserve component order and invariant numeric output.</summary>
    [Theory]
    [MemberData(nameof(ValidVectorCases))]
    public void Parse_ValidVector_ExposesComponentsAndFormatsInvariantly(
        ParameterKind kind,
        string text,
        double[] expected,
        string expectedFormat)
    {
        var value = ParameterValue.Parse(kind, text);

        Assert.Equal(expected, ParameterValue.Components(value));
        Assert.Equal(expectedFormat, ParameterValue.Format(value));
    }

    /// <summary>Normalize whitespace between vector elements.</summary>
    [Theory]
    [InlineData(ParameterKind.Vector2, "  1   2  ", "1 2")]
    [InlineData(ParameterKind.Vector3, "  -1   0\t 1.5  ", "-1 0 1.5")]
    [InlineData(ParameterKind.Vector4, " 1  2    3   4 ", "1 2 3 4")]
    public void Parse_AcceptsSurroundingAndRepeatedSpaces_AndFormatNormalizesSpaces(
        ParameterKind kind,
        string text,
        string expectedFormat)
    {
        var value = ParameterValue.Parse(kind, text);

        Assert.Equal(expectedFormat, ParameterValue.Format(value));
    }

    public static TheoryData<ParameterKind, string> MalformedVectorCases => new()
    {
        // Missing or empty components.
        { ParameterKind.Vector2, "" },
        { ParameterKind.Vector2, "   " },
        { ParameterKind.Vector2, "1" },
        { ParameterKind.Vector2, "1 " },
        { ParameterKind.Vector3, "" },
        { ParameterKind.Vector3, "1 2" },
        { ParameterKind.Vector3, "1 2 " },
        { ParameterKind.Vector4, "" },
        { ParameterKind.Vector4, "1 2 3" },
        { ParameterKind.Vector4, "1 2 3 " },

        // Too many components.
        { ParameterKind.Vector2, "1 2 3" },
        { ParameterKind.Vector2, "1 2 3 4" },
        { ParameterKind.Vector3, "1 2 3 4" },
        { ParameterKind.Vector4, "1 2 3 4 5" },

        // Non-numeric or malformed components.
        { ParameterKind.Vector2, "a 2" },
        { ParameterKind.Vector2, "1 b" },
        { ParameterKind.Vector2, "1,5 2" },
        { ParameterKind.Vector2, "1 2,5" },
        { ParameterKind.Vector2, "1.2.3 4" },
        { ParameterKind.Vector2, "--1 2" },
        { ParameterKind.Vector2, "0x1 2" },
        { ParameterKind.Vector2, "1e 2" },
        { ParameterKind.Vector3, "1 2 nope" },
        { ParameterKind.Vector3, "1 2,5 3" },
        { ParameterKind.Vector3, "1 2 3x" },
        { ParameterKind.Vector4, "1 2 3 4x" },
        { ParameterKind.Vector4, "1 2 3 4,5" },
        { ParameterKind.Vector4, "1 2 3 4.5.6" },

        // Non-finite values are rejected.
        { ParameterKind.Vector2, "NaN 2" },
        { ParameterKind.Vector2, "1 Infinity" },
        { ParameterKind.Vector2, "-Infinity 2" },
        { ParameterKind.Vector3, "1 NaN 3" },
        { ParameterKind.Vector3, "1 2 Infinity" },
        { ParameterKind.Vector3, "1 -Infinity 3" },
        { ParameterKind.Vector4, "1 2 3 NaN" },
        { ParameterKind.Vector4, "1 2 Infinity 4" },
        { ParameterKind.Vector4, "1 2 3 -Infinity" },
        { ParameterKind.Vector2, "1e309 2" },
        { ParameterKind.Vector3, "1 2 -1e309" },
        { ParameterKind.Vector4, "1 2 3 1e309" },
    };

    /// <summary>Require each expected component to parse.</summary>
    [Theory]
    [MemberData(nameof(MalformedVectorCases))]
    public void Parse_MalformedOrMissingComponents_ThrowsFormatException(ParameterKind kind, string text)
    {
        Assert.Throws<FormatException>(() =>
        {
            _ = ParameterValue.Parse(kind, text);
        });
    }

    public static TheoryData<ParameterKind, string, double[]?, double[]?> ValidBoundCases => new()
    {
        // Exact inclusive boundaries for every component.
        { ParameterKind.Vector2, "0 10", new double[] { 0, 10 }, new double[] { 0, 10 } },
        { ParameterKind.Vector2, "-100 -200", new double[] { -100, -200 }, new double[] { 100, 200 } },
        { ParameterKind.Vector3, "0 5 10", new double[] { 0, 5, 10 }, new double[] { 0, 5, 10 } },
        { ParameterKind.Vector4, "-1 -0.5 0.5 1", new double[] { -1, -0.5, 0.5, 1 }, new double[] { -1, -0.5, 0.5, 1 } },

        // Scalar bounds apply to each component.
        { ParameterKind.Vector2, "5 5", new double[] { 0 }, new double[] { 10 } },
        { ParameterKind.Vector3, "0 0 0", new double[] { 0 }, new double[] { 0 } },
        { ParameterKind.Vector4, "-10 0 5 10", new double[] { -10 }, new double[] { 10 } },

        // Null and empty bounds mean unbounded.
        { ParameterKind.Vector2, "1000000 -1000000", null, null },
        { ParameterKind.Vector3, "1 2 3", Array.Empty<double>(), Array.Empty<double>() },
        { ParameterKind.Vector4, "-5 0 5 10", null, Array.Empty<double>() },
        { ParameterKind.Vector4, "-5 0 5 10", Array.Empty<double>(), null },
    };

    /// <summary>Accept both endpoints of the permitted interval.</summary>
    [Theory]
    [MemberData(nameof(ValidBoundCases))]
    public void Validate_WithinInclusiveBoundaries_DoesNotThrow(
        ParameterKind kind,
        string text,
        double[]? minimum,
        double[]? maximum)
    {
        var value = ParameterValue.Parse(kind, text);

        ParameterValue.Validate(value, minimum, maximum);
    }

    public static TheoryData<ParameterKind, string, double[]?, double[]?> OutOfRangeCases => new()
    {
        { ParameterKind.Vector2, "-0.0001 0", new double[] { 0 }, null },
        { ParameterKind.Vector2, "0 0.0001", null, new double[] { 0 } },
        { ParameterKind.Vector2, "1 2", new double[] { 1.5 }, null },
        { ParameterKind.Vector2, "1 2", null, new double[] { 1.5 } },
        { ParameterKind.Vector3, "1 2 3", new double[] { 1, 2.1, 0 }, null },
        { ParameterKind.Vector3, "1 2 3", null, new double[] { 10, 10, 2.999 } },
        { ParameterKind.Vector4, "1 2 3 4", new double[] { 1, 2, 3, 5 }, null },
        { ParameterKind.Vector4, "1 2 3 4", null, new double[] { 0, 0, 0, 3.999 } },
    };

    /// <summary>Reject values beyond per-component bounds.</summary>
    [Theory]
    [MemberData(nameof(OutOfRangeCases))]
    public void Validate_OutsideBoundaries_ThrowsArgumentOutOfRangeException(
        ParameterKind kind,
        string text,
        double[]? minimum,
        double[]? maximum)
    {
        var value = ParameterValue.Parse(kind, text);

        Assert.Throws<ArgumentOutOfRangeException>("value", () =>
            ParameterValue.Validate(value, minimum, maximum));
    }

    public static TheoryData<ParameterKind, string, double[]?, double[]?> MismatchedBoundCases => new()
    {
        { ParameterKind.Vector2, "1 2", new double[] { 0, 0, 0 }, null },
        { ParameterKind.Vector2, "1 2", null, new double[] { 10, 10, 10 } },
        { ParameterKind.Vector3, "1 2 3", new double[] { 0, 0 }, null },
        { ParameterKind.Vector3, "1 2 3", null, new double[] { 10, 10, 10, 10 } },
        { ParameterKind.Vector4, "1 2 3 4", new double[] { 0, 0, 0 }, null },
        { ParameterKind.Vector4, "1 2 3 4", null, new double[] { 10, 10, 10, 10, 10 } },
        { ParameterKind.Vector4, "1 2 3 4", new double[] { 0, 0, 0 }, new double[] { 10, 10 } },
    };

    /// <summary>Require matching constraint dimensions.</summary>
    [Theory]
    [MemberData(nameof(MismatchedBoundCases))]
    public void Validate_BoundLengthMismatch_ThrowsInvalidDataException(
        ParameterKind kind,
        string text,
        double[]? minimum,
        double[]? maximum)
    {
        var value = ParameterValue.Parse(kind, text);

        var exception = Assert.Throws<InvalidDataException>(() =>
            ParameterValue.Validate(value, minimum, maximum));
        Assert.Equal("Mismatched parameter bounds", exception.Message);
    }

    /// <summary>Keep serialized vectors independent of decimal locale.</summary>
    [Theory]
    [InlineData("fr-FR")]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void ParseAndFormat_Vectors_IgnoreCurrentCultureWithCommaDecimals(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            var value = ParameterValue.Parse(ParameterKind.Vector3, "1.5 -2.25 3.125");

            Assert.Equal(new double[] { 1.5, -2.25, 3.125 }, ParameterValue.Components(value));
            Assert.Equal("1.5 -2.25 3.125", ParameterValue.Format(value));

            Assert.Throws<FormatException>(() =>
            {
                _ = ParameterValue.Parse(ParameterKind.Vector2, "1,5 -2,25");
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    /// <summary>Ignore customized numeric symbols in stored values.</summary>
    [Fact]
    public void ParseAndFormat_CustomCultureSymbols_AreNotUsed()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = ",";
            culture.NumberFormat.NumberGroupSeparator = ".";
            culture.NumberFormat.NegativeSign = "~";
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            var value2 = ParameterValue.Parse(ParameterKind.Vector2, "-0.75 1.5");
            var value3 = ParameterValue.Parse(ParameterKind.Vector3, "1 2.5 3");
            var value4 = ParameterValue.Parse(ParameterKind.Vector4, "-1 -2.25 3.5 4");

            Assert.Equal(new double[] { -0.75, 1.5 }, ParameterValue.Components(value2));
            Assert.Equal("-0.75 1.5", ParameterValue.Format(value2));
            Assert.Equal(new double[] { 1, 2.5, 3 }, ParameterValue.Components(value3));
            Assert.Equal("1 2.5 3", ParameterValue.Format(value3));
            Assert.Equal(new double[] { -1, -2.25, 3.5, 4 }, ParameterValue.Components(value4));
            Assert.Equal("-1 -2.25 3.5 4", ParameterValue.Format(value4));

            Assert.Throws<FormatException>(() =>
            {
                _ = ParameterValue.Parse(ParameterKind.Vector4, "1 2 3,5 4");
            });
            Assert.Throws<FormatException>(() =>
            {
                _ = ParameterValue.Parse(ParameterKind.Vector3, "~1 2 3");
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    /// <summary>Reject culture-specific grouping in project vectors.</summary>
    [Theory]
    [InlineData("1,5 2")]
    [InlineData("1 2,5")]
    [InlineData("1.5,0 2")]
    [InlineData("1 2,000.5")]
    public void Parse_VectorWithNonInvariantGroupingOrDecimal_ThrowsFormatException(string text)
    {
        Assert.Throws<FormatException>(() =>
        {
            _ = ParameterValue.Parse(ParameterKind.Vector2, text);
        });
    }
}
