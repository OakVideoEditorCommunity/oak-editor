using Oak.Application;
using Quercus;
using Xunit;

public class FadeTimeTests
{
    /// <summary>Preserve exact fade durations.</summary>
    [Theory]
    [InlineData("0", 0, 1)]
    [InlineData(" 12 ", 12, 1)]
    [InlineData("2/3", 2, 3)]
    [InlineData(".125", 125, 1000)]
    [InlineData("1.25", 125, 100)]
    [InlineData("0.000000001", 1, 1000000000)]
    public void ExactSeconds(string text, int n, int d) =>
        Assert.Equal(new Rational(n, d), FadeTime.Parse(text));

    /// <summary>Reject invalid and overflowing time values.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1/")]
    [InlineData("1/0")]
    [InlineData("-1")]
    [InlineData("-0.2")]
    [InlineData("1/2/3")]
    [InlineData("2.3.4")]
    [InlineData("1,2")]
    [InlineData(".")]
    [InlineData("0.0000000001")]
    [InlineData("2147483648")]
    public void RejectsMalformedOrUnrepresentableTimes(string? text) =>
        Assert.Throws<FormatException>(() => FadeTime.Parse(text));

    /// <summary>Keep clip controls within native duration limits.</summary>
    [Fact]
    public void ClipControlsFollowEngineLimits()
    {
        foreach (var control in new[] { AudioChain.ClipGain, AudioChain.ClipPan })
        {
            control.Validate(control.Default);
            control.Validate(control.Minimum);
            control.Validate(control.Maximum);
            Assert.Throws<ArgumentOutOfRangeException>(() => control.Validate(double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => control.Validate(Math.BitDecrement(control.Minimum)));
            Assert.Throws<ArgumentOutOfRangeException>(() => control.Validate(Math.BitIncrement(control.Maximum)));
        }
    }
}
