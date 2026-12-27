using Oak.Application;
using Quercus;
using Xunit;

public class KeyTimeTests
{
    /// <summary>Read fractional seconds without intermediate rounding.</summary>
    [Theory]
    [InlineData("0", 0L, 1L)]
    [InlineData(" 12 ", 12L, 1L)]
    [InlineData("9223372036854775807", 9223372036854775807L, 1L)]
    [InlineData("2/3", 2L, 3L)]
    [InlineData("0/5", 0L, 5L)]
    [InlineData("9223372036854775807/9223372036854775806", 9223372036854775807L, 9223372036854775806L)]
    [InlineData("1/9223372036854775807", 1L, 9223372036854775807L)]
    [InlineData(".125", 125L, 1000L)]
    [InlineData("1.25", 125L, 100L)]
    [InlineData("0.000000001", 1L, 1_000_000_000L)]
    [InlineData(".000000001", 1L, 1_000_000_000L)]
    [InlineData("9223372036.854775807", 9223372036854775807L, 1_000_000_000L)]
    public void ParsesExactRationals(string text, long numerator, long denominator) =>
        Assert.Equal(new Rational(numerator, denominator), KeyTime.Parse(text));

    /// <summary>Reject malformed input and arithmetic overflow.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("seconds")]
    [InlineData("1/")]
    [InlineData("/2")]
    [InlineData("1/0")]
    [InlineData("0/0")]
    [InlineData("-1")]
    [InlineData("-0.2")]
    [InlineData("1/-2")]
    [InlineData("-1/2")]
    [InlineData("+1")]
    [InlineData("1/2/3")]
    [InlineData("1//2")]
    [InlineData("2.3.4")]
    [InlineData("1,2")]
    [InlineData(".")]
    [InlineData("1.")]
    [InlineData("1 2")]
    [InlineData("1 / 2")]
    [InlineData("0.0000000001")]
    [InlineData("0.1234567890")]
    [InlineData("9223372036854775808")]
    [InlineData("-9223372036854775808")]
    [InlineData("9223372036854775808/1")]
    [InlineData("1/9223372036854775808")]
    [InlineData("9223372036854775807.0")]
    [InlineData("922337203685477580.8")]
    public void RejectsMalformedOrOverflowTimes(string? text) =>
        Assert.Throws<FormatException>(() => KeyTime.Parse(text));

    /// <summary>Display integral and fractional times distinctly.</summary>
    [Theory]
    [InlineData(0L, 1L, "0")]
    [InlineData(0L, 5L, "0")]
    [InlineData(12L, 1L, "12")]
    [InlineData(8L, 4L, "2")]
    [InlineData(2L, 3L, "2/3")]
    [InlineData(9223372036854775807L, 1L, "9223372036854775807")]
    public void FormatsWholeAndFractionalSeconds(long numerator, long denominator, string expected) =>
        Assert.Equal(expected, KeyTime.Format(new Rational(numerator, denominator)));

    /// <summary>Avoid spurious fractions at decimal boundaries.</summary>
    [Fact]
    public void FormatsDecimalBoundariesAsIntegers()
    {
        Assert.Equal("1", KeyTime.Format(KeyTime.Parse("1.000000000")));
        Assert.Equal("0", KeyTime.Format(KeyTime.Parse("0.000000000")));
        Assert.Equal(
            "9223372036854775807/1000000000",
            KeyTime.Format(KeyTime.Parse("9223372036.854775807")));
    }

    /// <summary>Retain full-width timing values through formatting.</summary>
    [Fact]
    public void LongRangeValuesRoundTrip()
    {
        var values = new[]
        {
            new Rational(0, 1),
            new Rational(1, 1),
            new Rational(long.MaxValue, 1),
            new Rational(long.MaxValue - 1, long.MaxValue),
            new Rational(long.MaxValue, long.MaxValue - 1),
            new Rational(long.MaxValue - 2, 2),
            new Rational(1, long.MaxValue),
            new Rational(long.MaxValue, 1_000_000_000),
        };

        foreach (var value in values)
        {
            string formatted = KeyTime.Format(value);
            Assert.Equal(value, KeyTime.Parse(formatted));
        }
    }
}
