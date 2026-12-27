using Oak.Application;
using Quercus;
using Xunit;

public class FrameTimeTests
{
    /// <summary>Accept equivalent textual speed representations.</summary>
    [Theory]
    [InlineData(" 2 ", 2)]
    [InlineData(" 200 % ", 2)]
    [InlineData("0,5", .5)]
    [InlineData("0.75", .75)]
    [InlineData("12,5%", .125)]
    public void ClipSpeedUsesMultipliersOrPercentages(string input, double expected) =>
        Assert.Equal(expected, FrameTime.ParseSpeed(input, System.Globalization.CultureInfo.GetCultureInfo("de-DE")));

    /// <summary>Reject rates that cannot drive playback.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-0.1")]
    [InlineData("1e-7%")]
    [InlineData("NaN")]
    [InlineData("1e309")]
    [InlineData("100%%")]
    [InlineData("1,500")]
    public void RejectInvalidClipSpeeds(string input) =>
        Assert.ThrowsAny<Exception>(() => FrameTime.ParseSpeed(input, System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Convert both endpoints before computing a duration.</summary>
    [Fact]
    public void SourceMarksMapBothBoundariesToSequenceTicks()
    {
        Rational film = new(24, 1), video = new(30000, 1001);
        long length = FrameTime.Count(new(101, 100), new(60, 1));
        Assert.Equal((10L, 51L), FrameTime.SourceRange(5, 31, new(30, 1), new(60, 1), length));
        Assert.Throws<InvalidOperationException>(() => FrameTime.SourceRange(31, 32, new(30, 1), new(60, 1), length));
        Assert.Equal((0L, 30L), FrameTime.SourceRange(0, 24, film, video));
        Assert.Equal((2L, 1L), FrameTime.SourceRange(1, 2, film, video));
        Assert.Equal((30L, 30L), FrameTime.SourceRange(30, 60, video, video));
        Assert.Throws<InvalidOperationException>(() => FrameTime.SourceRange(1, 2, new(60, 1), film));
        Assert.Throws<ArgumentException>(() => FrameTime.SourceRange(-1, 1, film, video));
        Assert.Throws<ArgumentException>(() => FrameTime.SourceRange(2, 2, film, video));
        Assert.Throws<ArgumentException>(() => FrameTime.SourceRange(0, 1, default, video));
        Assert.Throws<ArgumentException>(() => FrameTime.SourceRange(0, 1, film, default));
        Assert.Throws<OverflowException>(() => FrameTime.SourceRange(1, long.MaxValue, video, film));
    }

    /// <summary>Avoid resuming on a sample before the chosen frame.</summary>
    [Theory]
    [InlineData(24, 1)]
    [InlineData(25, 1)]
    [InlineData(30, 1)]
    [InlineData(24000, 1001)]
    [InlineData(30000, 1001)]
    [InlineData(60000, 1001)]
    [InlineData(120, 1)]
    public void ResumeAlwaysChoosesFirstSampleInsideFrame(int n, int d)
    {
        var rate = new Rational(n, d);
        for (long frame = 0; frame < 500000; frame += 173)
        {
            long sample = FrameTime.FirstSample(frame, rate);
            Assert.Equal(frame, sample * n / (48000 * d));
            Assert.True((sample - 1) * n < frame * 48000 * d);
        }
    }

    /// <summary>Quantize in the source clock before conversion.</summary>
    [Theory]
    [InlineData(67, 2, 4)]
    [InlineData(1, 1, 2)]
    [InlineData(1000, 30, 60)]
    [InlineData(50, 2, 4)]
    public void ContainerTicksSnapBeforeChangingRate(int milliseconds, int sourceFrames, int targetFrames)
    {
        var length = FrameTime.SourceLength(new(milliseconds, 1000), new(30, 1));
        Assert.Equal(sourceFrames, FrameTime.Count(length, new(30, 1)));
        Assert.Equal(targetFrames, FrameTime.Count(length, new(60, 1)));
    }

    /// <summary>Avoid creating unbounded clips from missing timing.</summary>
    [Fact]
    public void InvalidRatesAndUnknownDurationsDoNotCreateClips()
    {
        Rational rate = new(24, 1);
        foreach (var unknown in new Rational[] { default, new(0, 1), new(-1, 1) })
        {
            Assert.Equal(default, FrameTime.SourceLength(rate, unknown));
            Assert.Equal(default, FrameTime.SourceLength(unknown, rate));
            Assert.Equal(0, FrameTime.Count(rate, unknown));
            Assert.Equal(0, FrameTime.Count(unknown, rate));
        }
        Assert.Throws<OverflowException>(() => FrameTime.Count(new(long.MaxValue, 1), rate));
        Assert.Throws<OverflowException>(() => FrameTime.FirstSample(long.MaxValue, new(30000, 1001)));
    }
}
