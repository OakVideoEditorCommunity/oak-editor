using System.Globalization;
using Oak.Application;
using Xunit;

public sealed class CaptionTypographyTests
{
    /// <summary>Scale point sizes relative to the sequence raster.</summary>
    [Theory]
    [InlineData(720, "27")]
    [InlineData(1080, "40.5")]
    [InlineData(2160, "81")]
    public void PointSizeUsesSequenceHeight(int height, string expected)
    {
        Assert.Equal(expected, CaptionTypography.Points(.05, height, CultureInfo.InvariantCulture));
        Assert.True(CaptionTypography.TryFraction(expected, .08, height, CultureInfo.InvariantCulture, out double result));
        Assert.Equal(.05, result, 12);
    }

    /// <summary>Avoid size drift when only color changes.</summary>
    [Fact]
    public void EditingColorDoesNotRoundExistingFontSize()
    {
        const double original = .047123456789;
        var culture = CultureInfo.GetCultureInfo("de-DE");
        string display = CaptionTypography.Points(original, 1080, culture);
        Assert.Contains(",", display);
        Assert.True(CaptionTypography.TryFraction(display, original, 1080, culture, out double preserved));
        Assert.Equal(original, preserved);
        foreach (var text in new[] { "40.5", "40,5" })
        {
            Assert.True(CaptionTypography.TryFraction(text, original, 1080, culture, out double size));
            Assert.Equal(.05, size, 12);
        }
    }

    /// <summary>Validate typographic input before conversion.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-4")]
    [InlineData("0")]
    [InlineData("810.001")]
    public void RejectsInvalidPointSizes(string input)
    {
        Assert.False(CaptionTypography.TryFraction(input, .05, 1080, CultureInfo.InvariantCulture, out double value));
        Assert.Equal(.05, value);
    }

    /// <summary>Keep conversion within the supported raster range.</summary>
    [Fact]
    public void HandlesFrameLimitAndInvalidSequence()
    {
        var culture = CultureInfo.InvariantCulture;
        Assert.True(CaptionTypography.TryFraction("810", .05, 1080, culture, out double max));
        Assert.Equal(1d, max);
        Assert.False(CaptionTypography.TryFraction("12", .05, 0, culture, out _));
        Assert.False(CaptionTypography.TryFraction("12", double.NaN, 1080, culture, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptionTypography.Points(.05, 0, culture));
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptionTypography.Points(-1, 1080, culture));
    }

    /// <summary>Relate effect pixels to the effective em size.</summary>
    [Theory]
    [InlineData(.05, 0, 1080, .1, "0")]
    [InlineData(.05, .5, 1080, .1, "3")]
    [InlineData(.05, .5, 1080, .2, "6")]
    [InlineData(.1, .25, 720, .1, "2")]
    public void EffectPixelsUseFontSizeHeightAndEmRatio(double size, double effect, int height,
        double emRatio, string expected)
    {
        Assert.Equal(expected, CaptionTypography.EffectPixels(size, effect, height, emRatio,
            CultureInfo.InvariantCulture));
    }

    /// <summary>Avoid rewriting project ratios on a no-op edit.</summary>
    [Fact]
    public void UnchangedEffectTextPreservesOriginalRatio()
    {
        const double original = 1.234567890123;
        var culture = CultureInfo.GetCultureInfo("de-DE");
        string display = CaptionTypography.EffectPixels(.047123456789, original, 1080, .1, culture);
        Assert.True(CaptionTypography.TryEffect(display, original, .047123456789, 1080, .1, culture,
            out double preserved));
        Assert.Equal(original, preserved);
    }

    /// <summary>Accept localized and invariant numeric input.</summary>
    [Fact]
    public void EffectInputUsesCurrentCultureAndInvariantFallback()
    {
        var culture = CultureInfo.GetCultureInfo("de-DE");
        foreach (var text in new[] { "2.5", "2,5" })
        {
            Assert.True(CaptionTypography.TryEffect(text, .5, .05, 1080, .1, culture,
                out double effect));
            Assert.Equal(2.5 / 5.4, effect, 12);
        }
    }

    /// <summary>Resolve effects against the newly entered size.</summary>
    [Fact]
    public void EffectInputHonorsEditedFontSize()
    {
        var culture = CultureInfo.InvariantCulture;
        string display = CaptionTypography.EffectPixels(.05, .5, 1080, .1, culture);
        Assert.Equal("3", display);
        Assert.True(CaptionTypography.TryEffect(display, .5, .1, 1080, .1, culture,
            out double effect));
        Assert.Equal(3 / 10.8, effect, 12);
        Assert.Equal("3", CaptionTypography.EffectPixels(.1, effect, 1080, .1, culture));
    }

    /// <summary>Prevent an extra pixel after round-trip conversion.</summary>
    [Theory]
    [InlineData(.05, 1080, .1, 1)]
    [InlineData(.05, 1080, .1, 3)]
    [InlineData(.047123456789, 1080, .2, 7)]
    [InlineData(.1, 720, .1, 4)]
    public void ReconvertedIntegerPixelsDoNotRoundUp(double size, int height, double emRatio, int pixels)
    {
        var culture = CultureInfo.InvariantCulture;
        Assert.True(CaptionTypography.TryEffect(pixels.ToString(culture), 0, size, height, emRatio,
            culture, out double effect));
        Assert.True(effect * size * height * emRatio <= pixels);
        Assert.Equal(pixels.ToString(culture), CaptionTypography.EffectPixels(size, effect, height,
            emRatio, culture));
    }

    /// <summary>Reject invalid pixel distances.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-1")]
    [InlineData("10.801")]
    public void RejectsInvalidEffectPixels(string input)
    {
        Assert.False(CaptionTypography.TryEffect(input, .5, .05, 1080, .1,
            CultureInfo.InvariantCulture, out double effect));
        Assert.Equal(.5, effect);
    }

    /// <summary>Preserve native ratio constraints after unit conversion.</summary>
    [Fact]
    public void EffectInputKeepsProjectRatioLimits()
    {
        var culture = CultureInfo.InvariantCulture;
        Assert.True(CaptionTypography.TryEffect("0", 2, .05, 1080, .1, culture, out double zero));
        Assert.Equal(0, zero);
        Assert.True(CaptionTypography.TryEffect("3", .5, .05, 1080, .1, culture, out double unchanged));
        Assert.Equal(.5, unchanged);
        Assert.True(CaptionTypography.TryEffect("11", 2, .05, 1080, .1, culture, out double maximum));
        Assert.Equal(2, maximum);
        Assert.False(CaptionTypography.TryEffect("1", .5, 0, 1080, .1, culture, out _));
        Assert.False(CaptionTypography.TryEffect("1", .5, .05, 0, .1, culture, out _));
        Assert.False(CaptionTypography.TryEffect("1", .5, .05, 1080, 0, culture, out _));
    }

    /// <summary>Keep project font names even when locally unavailable.</summary>
    [Fact]
    public void FamilyListPreservesMissingAndExistingSpelling()
    {
        var installed = new[] { "Noto Sans", "", "Arial", "arial" };
        var missing = CaptionTypography.Families(installed, "Absent");
        Assert.Equal(4, missing.Length);
        Assert.Equal("", missing[0].Name);
        Assert.True(missing[1].Missing);
        Assert.Equal("Absent", missing[1].Name);
        var known = CaptionTypography.Families(installed, "ARIAL");
        Assert.Equal(3, known.Length);
        Assert.Equal("ARIAL", known[1].Name);
        Assert.DoesNotContain(known, f => f.Missing);
        Assert.Single(CaptionTypography.Families([], ""));
    }
}
