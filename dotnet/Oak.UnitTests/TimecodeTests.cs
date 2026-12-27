using Oak.Application;
using Quercus;
using Xunit;

public class TimecodeTests
{
    /// <summary>Check non-drop frame numbering.</summary>
    [Theory]
    [InlineData(0, 25, 1, "00:00:00:00")]
    [InlineData(6468, 25, 1, "00:04:18:18")]
    [InlineData(-25, 25, 1, "-00:00:01:00")]
    [InlineData(1800, 30000, 1001, "00:01:00:00")]
    [InlineData(23, 24000, 1001, "00:00:00:23")]
    [InlineData(119, 120, 1, "00:00:00:119")]
    [InlineData(2, 1, 10, "00:00:02:00")]
    [InlineData(long.MinValue, 1, 1, "-2562047788015215:30:08:00")]
    public void NonDrop(long frame, long n, long d, string expected) =>
        Assert.Equal(expected, Timecode.Format(frame, new(n, d)));

    /// <summary>Require a frame rate to interpret timecode.</summary>
    [Fact]
    public void RejectMissingRate() =>
        Assert.Throws<ArgumentException>(() => Timecode.Format(1, default));
}
