using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class ExportSettingsTests
{
    /// <summary>Include audio and the full timeline by default.</summary>
    [Fact]
    public void DefaultsExportEntireSequenceWithAudio()
    {
        var settings = new ExportSettings();
        Assert.True(settings.IncludeAudio);
        Assert.Equal(192, settings.AacKbps);
        Assert.Null(settings.Range);
        var length = new Rational(1001, 30000);
        Assert.Equal(length, settings.Duration(length));
    }

    /// <summary>Accept endpoints at both sequence limits.</summary>
    [Fact]
    public void RangeIncludesZeroAndAllowsEndExactlyAtSequenceLength()
    {
        var settings = new ExportSettings(Range: (new Rational(0, 1), new Rational(3, 2)));
        Assert.Equal(new Rational(3, 2), settings.Duration(new Rational(6, 4)));
    }

    /// <summary>Validate sequence length independently of range overrides.</summary>
    [Fact]
    public void InvalidSequenceLengthFailsEvenWhenAnExplicitRangeWasProvided()
    {
        foreach (var length in new[] { default(Rational), new Rational(0, 1), new Rational(-1, 1) })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ExportSettings().Duration(length));
            var settings = new ExportSettings(Range: (new Rational(0, 1), new Rational(1, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => settings.Duration(length));
        }
    }

    /// <summary>Reject inverted and out-of-bounds intervals.</summary>
    [Theory]
    [InlineData(-1, 4, 1, 1)] // Negative start.
    [InlineData(1, 2, 2, 4)]  // Empty range with different time bases.
    [InlineData(2, 3, 1, 2)]  // Reversed.
    [InlineData(0, 1, 7, 3)]  // Beyond the sequence.
    [InlineData(0, 0, 1, 1)]
    [InlineData(0, 1, 0, 0)]
    public void InvalidRangeBoundsFail(int start, int startBase, int end, int endBase)
    {
        // default(Rational) is the zero-denominator value obtainable without
        // triggering the constructor's own guard before reaching Duration.
        Rational first = startBase == 0 ? default : new(start, startBase);
        Rational limit = endBase == 0 ? default : new(end, endBase);
        var settings = new ExportSettings(Range: (first, limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.Duration(new Rational(2, 1)));
    }

    /// <summary>Reserve audio bytes for the requested duration only.</summary>
    [Theory]
    [InlineData(0L, 6_291_456L)]
    [InlineData(128_000L, 6_163_456L)]
    [InlineData(320_000L, 5_971_456L)]
    public void TargetSizeBudgetsAudioOnlyForTheExportedRange(long audioRate, long videoRate)
    {
        var settings = new ExportSettings(Range: (new Rational(1, 6), new Rational(3, 2)));
        var duration = settings.Duration(new Rational(30, 1));
        // 1 MiB over 4/3 seconds yields 6,291,456 bits/s before audio.
        var size = new VideoQuality(VideoQualityMode.Mebibytes, 1);
        Assert.Equal((0, 0, videoRate), VideoQuality.Resolve(ExportPreset.H264, size, duration, audioRate));
    }

    /// <summary>Ensure a size target leaves a positive video budget.</summary>
    [Theory]
    [InlineData(131_072L)]
    [InlineData(192_000L)]
    public void TargetSizeMustLeaveRoomForVideo(long audioRate)
    {
        var duration = new Rational(64, 1);
        var size = new VideoQuality(VideoQualityMode.Mebibytes, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VideoQuality.Resolve(ExportPreset.H264, size, duration, audioRate));
    }

    /// <summary>Treat explicit video bitrate as a separate stream budget.</summary>
    [Fact]
    public void ExplicitVideoBitrateDoesNotIncludeAudio()
    {
        var target = new VideoQuality(VideoQualityMode.Megabits, 2.5);
        Assert.Equal((0, 0, 2_500_000L),
            VideoQuality.Resolve(ExportPreset.H264, target, new Rational(64, 1), 320_000));
    }
}
