using Quercus;
using Xunit;

public sealed class WaveformTests
{
    /// <summary>Limit the envelope to real samples without smoothing away peaks.</summary>
    [Fact]
    public void EnvelopeClipsToSourceAndPreservesPeaks()
    {
        var w = new Waveform([new(-.25f, .1f), new(-.1f, .9f), new(-.5f, .2f)], 2);
        Assert.Equal(new AudioPeak(-.25f, .1f), w.Range(-1, .5));
        Assert.Equal(new AudioPeak(-.1f, .9f), w.Range(.51, .52));
        Assert.Equal(new AudioPeak(-.5f, .9f), w.Range(2, .49));
        Assert.Equal(default, w.Range(-1, 0));
        Assert.Equal(default, w.Range(1.5, 2));
        Assert.Equal(default, w.Range(.2, .2));
        Assert.Equal(default, w.Range(double.NaN, 0));
    }

    /// <summary>Translate the requested interval into source coordinates.</summary>
    [Theory]
    [InlineData(false, 2, 5)]
    [InlineData(true, 2, 11)]
    [InlineData(false, 0, 3)]
    public void SourceMapping(bool backwards, double speed, double expected) =>
        Assert.Equal(expected, new AudioSource("clip", 3, 10, speed, backwards).Time(1));

    /// <summary>Validate waveform requests before dispatch.</summary>
    [Fact]
    public void RejectInvalidRequestsBeforeSubmission()
    {
        Assert.Throws<ArgumentException>(() => Waveform.Extract(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => Waveform.Extract("clip", -1));
        Assert.Throws<OperationCanceledException>(() => Waveform.Extract("clip", cancel: new(true)));
    }

    /// <summary>Preserve usable partial audio while rejecting invalid inputs.</summary>
    [Fact]
    public void SyncRejectsInvalidSourcesAndPreservesPartialWindow()
    {
        var source = new AudioSource("fixture", 0, .075, 1, false);
        var wave = new Waveform([new(-.25f, .1f), new(-.1f, .5f)], 20);
        Assert.Equal(new[] { .25, .5 }, Synchronization.Envelope(source, wave, default));
        foreach (var invalid in new[] { source with { Duration = 0 }, source with { Speed = 0 },
            source with { Reversed = true } })
            Assert.Throws<InvalidOperationException>(() => Synchronization.Envelope(invalid, wave, default));
        Assert.Throws<OperationCanceledException>(() => Synchronization.Envelope(source, wave, new(true)));
    }

    /// <summary>Require enough sources and stop promptly on cancellation.</summary>
    [Fact]
    public void SyncNeedsTwoUsableSourcesAndHonoursCancellation()
    {
        var source = new AudioSource("fixture", 0, 1, 1, false);
        var clip = new SyncWindow(1, new(0, 1), new(0, 1), null, source);
        SyncWindow[] pair = [clip, clip with { Clip = 2 }];
        Assert.Throws<InvalidOperationException>(() => Synchronization.SourceTimes(pair));
        Assert.Throws<InvalidOperationException>(() =>
            Synchronization.Waveforms([clip, clip with { Audio = null }], false, default));
        Assert.Throws<InvalidOperationException>(() => Synchronization.Align(pair, _ => [1], false, default));
        Assert.Throws<OperationCanceledException>(() => Synchronization.Align(pair, _ => [1], false, new(true)));
    }

    /// <summary>Identify failed inputs without retrying after cancellation.</summary>
    [Fact]
    public void CameraFailuresIdentifyTheSourceAndCancellationStopsFallback()
    {
        Footage[] pair = [new(1, "first.mov", 1, 1, new(30,1), new(1,1), true),
            new(2, "second.mov", 1, 1, new(30,1), new(1,1), true)];
        Assert.Throws<ArgumentException>(() => Synchronization.CameraAudio(pair, default, [1]));
        var seen = new List<(int, int)>();
        // Provide audio data to the synchronization fixture.
        double[] Read(int index, int stream)
        {
            seen.Add((index, stream));
            return (index, stream) switch
            {
                (0, 0) => throw new IOException(),
                (0, 1) => [1, 2, 3, 4, 5, 6],
                _ => new double[20]
            };
        }
        var error = Assert.Throws<InvalidDataException>(() =>
            Synchronization.AlignCameras(pair, [2, 2], Read, default, null));
        Assert.Equal("second.mov", error.Message);
        Assert.Equal(new[] { (0,0), (0,1), (1,0), (1,1) }, seen);
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            Synchronization.AlignCameras(pair, [2, 2], (_, _) => { cts.Cancel(); return []; }, cts.Token, null));
    }
}
