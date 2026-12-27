using Oak.Application;
using Quercus;
using Xunit;

public sealed class CaptionClockTests
{
    /// <summary>Avoid accumulated drift when editing millisecond fields.</summary>
    [Theory]
    [InlineData(30000, 1001)]
    [InlineData(24000, 1001)]
    [InlineData(25, 1)]
    [InlineData(60, 1)]
    public void RoundTripsFramesWithoutAccumulatingMillisecondError(int numerator, int denominator)
    {
        Rational rate = new(numerator, denominator);
        foreach (int frame in new[] { 0, 1, 17, 29, 1799, 1800, 107892, int.MaxValue })
        {
            var (m, s, ms) = CaptionClock.Parts(frame, rate);
            Assert.True(CaptionClock.TryFrames(m.ToString(), s.ToString(), ms.ToString(), rate, out int actual));
            Assert.Equal(frame, actual);
        }
    }

    /// <summary>Choose the closest sequence frame.</summary>
    [Theory]
    [InlineData("0", "00", "000", 0)]
    [InlineData("0", "00", "019", 0)]
    [InlineData("0", "00", "020", 1)]
    [InlineData(" 1", "23 ", " 456 ", 2086)]
    [InlineData("1", "23", "456", 2086)]
    [InlineData("61", "00", "000", 91500)]
    public void RoundsToNearestFrame(string m, string s, string ms, int expected)
    {
        Assert.True(CaptionClock.TryFrames(m, s, ms, new(25, 1), out int actual));
        Assert.Equal(expected, actual);
    }

    /// <summary>Keep incomplete time input out of timeline edits.</summary>
    [Theory]
    [InlineData("", "1", "0")]
    [InlineData("1", "60", "0")]
    [InlineData("0", "00", "1000")]
    [InlineData("0", "0", "-1")]
    [InlineData("0", "1.0", "12")]
    [InlineData("2147483647", "59", "999")]
    public void InvalidDraftDoesNotProduceAFrame(string m, string s, string ms)
    {
        Assert.False(CaptionClock.TryFrames(m, s, ms, new(30000, 1001), out _));
    }

    /// <summary>Reject invalid inputs before time conversion.</summary>
    [Fact]
    public void RejectsInvalidRateOrFrame()
    {
        Assert.False(CaptionClock.TryFrames("0", "1", "0", default, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptionClock.Parts(1, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptionClock.Parts(-1, new(30, 1)));
    }
}
