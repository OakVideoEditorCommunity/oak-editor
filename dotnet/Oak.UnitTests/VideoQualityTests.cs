using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class VideoQualityTests
{
    private static (int RateControl, int Quality, long BitRate) Resolve(
        ExportPreset preset, VideoQuality? quality, long numerator = 1, long denominator = 1) =>
        VideoQuality.Resolve(preset, quality, new Rational(numerator, denominator));

    [Fact]
    public void H264DefaultsToCrf18()
    {
        var result = Resolve(ExportPreset.H264, null, 10, 1);
        Assert.Equal((1, 18, 0L), result);
    }

    [Theory]
    [InlineData(ExportPreset.H264Mkv)]
    [InlineData(ExportPreset.Hevc)]
    public void AdditionalVideoPresetsReuseVideoQuality(ExportPreset preset)
    {
        Assert.Equal((1, 18, 0L), Resolve(preset, null));
        Assert.Equal((2, 23, 0L), Resolve(preset, new VideoQuality(VideoQualityMode.Cqp, 23)));
        Assert.Equal((0, 0, 2_500_000L), Resolve(preset, new VideoQuality(VideoQualityMode.Megabits, 2.5)));
    }

    [Fact]
    public void DefaultsWithoutQualityControlsKeepExistingRateControl()
    {
        Assert.Equal((0, 0, 0L), Resolve(ExportPreset.ProRes, null));
        Assert.Equal((1, 18, 0L), Resolve(ExportPreset.Wave, null));
        Assert.Equal((1, 18, 0L), Resolve(ExportPreset.Flac, null));
        Assert.Equal((1, 18, 0L), Resolve(ExportPreset.M4a, null));
    }

    [Fact]
    public void UnsupportedPresetsRejectExplicitQuality()
    {
        var quality = new VideoQuality(VideoQualityMode.Crf, 18);
        Assert.Throws<ArgumentException>(() => Resolve(ExportPreset.Wave, quality));
        Assert.Throws<ArgumentException>(() => Resolve(ExportPreset.ProRes, quality));
        Assert.Throws<ArgumentException>(() => Resolve(ExportPreset.Flac, quality));
        Assert.Throws<ArgumentException>(() => Resolve(ExportPreset.M4a, quality));
        Assert.Throws<ArgumentException>(() =>
            Resolve(ExportPreset.ProRes, new VideoQuality(VideoQualityMode.Megabits, 10)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(18)]
    [InlineData(51)]
    public void CrfAcceptsIntegersInRange(double value)
    {
        var result = Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Crf, value));
        Assert.Equal((1, (int)value, 0L), result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(23)]
    [InlineData(51)]
    public void CqpAcceptsIntegersInRange(double value)
    {
        var result = Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Cqp, value));
        Assert.Equal((2, (int)value, 0L), result);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-0.5)]
    [InlineData(52)]
    [InlineData(18.5)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity)]
    public void CrfAndCqpRejectInvalidQuantizers(double value)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Crf, value)));
        Assert.ThrowsAny<ArgumentException>(() =>
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Cqp, value)));
    }

    [Theory]
    [InlineData(1.0, 1_000_000L)]
    [InlineData(2.5, 2_500_000L)]
    [InlineData(8.0, 8_000_000L)]
    [InlineData(0.1, 100_000L)]
    [InlineData(12.345, 12_345_000L)]
    public void MegabitsConvertsToTargetBitrate(double value, long expected)
    {
        var result = Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Megabits, value));
        Assert.Equal((0, 0, expected), result);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(0.0000001)]
    [InlineData(-0.001)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.MaxValue)]
    [InlineData(1e13)]
    public void MegabitsRejectsInvalidAndOverflowingValues(double value)
    {
        Assert.ThrowsAny<Exception>(() =>
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Megabits, value)));
    }

    [Fact]
    public void MebibytesUsesExactRationalDurationAndSubtractsAudio()
    {
        // 10 MiB over 10 seconds: 10 * 8 * 1024 * 1024 / 10 - 192000.
        Assert.Equal((0, 0, 8_196_608L),
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Mebibytes, 10), 10, 1));

        // 10 MiB over 10/3 seconds: 10 * 8 * 1024 * 1024 * 3 / 10 - 192000.
        Assert.Equal((0, 0, 24_973_824L),
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Mebibytes, 10), 10, 3));

        // 1 MiB over 1/30 second: 8 * 1024 * 1024 * 30 - 192000.
        Assert.Equal((0, 0, 251_466_240L),
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Mebibytes, 1), 1, 30));
    }

    [Fact]
    public void MebibytesSubtractsEntireAudioBudget()
    {
        var tenMiB = Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Mebibytes, 10)).BitRate;
        var eightMiB = Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Mebibytes, 8)).BitRate;
        Assert.Equal(2 * 1024 * 1024 * 8L, tenMiB - eightMiB);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.000001)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.MaxValue)]
    [InlineData(1e13)]
    public void MebibytesRejectsInvalidAndOverflowingValues(double value)
    {
        Assert.ThrowsAny<Exception>(() =>
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Mebibytes, value), 1, 1));
    }

    [Fact]
    public void MebibytesRejectsNonPositiveOrOverflowingDuration()
    {
        var quality = new VideoQuality(VideoQualityMode.Mebibytes, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => Resolve(ExportPreset.H264, quality, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Resolve(ExportPreset.H264, quality, -1, 1));
        Assert.Throws<OverflowException>(() =>
            Resolve(ExportPreset.H264, new VideoQuality(VideoQualityMode.Mebibytes, 1), 1, long.MaxValue));
    }

    [Fact]
    public void InvalidModeIsRejected()
    {
        var quality = new VideoQuality((VideoQualityMode)99, 18);
        Assert.Throws<ArgumentOutOfRangeException>(() => Resolve(ExportPreset.H264, quality));
    }

    [Fact]
    public void RecordCarriesModeAndValue()
    {
        var quality = new VideoQuality(VideoQualityMode.Cqp, 21);
        Assert.Equal(VideoQualityMode.Cqp, quality.Mode);
        Assert.Equal(21, quality.Value);
        Assert.Equal(new VideoQuality(VideoQualityMode.Cqp, 21), quality);
    }
}
