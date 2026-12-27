using Oak.Application;
using Xunit;

public sealed class ViewerPresentationTests
{
    /// <summary>Count presented tags while excluding discarded frames.</summary>
    [Fact]
    public void CountsBatchedFeedbackWithoutCountingDiscardedTags()
    {
        var meter = new ViewerPresentation();
        for (int i = 0; i <= 120; i++)
            meter.Sample(1 + 3 * i, 1 + 3 * i, i / 30d, 1 + 2 * i);
        Assert.Equal(60d, meter.Reading!.Value.FramesPerSecond, 3);
        Assert.Equal(ViewerFpsSource.DeliveredFrames, meter.Sample(1, 0, 4.3, 1)!.Value.Source);
    }

    /// <summary>Prefer measured presentation over delivery rate.</summary>
    [Fact]
    public void UsesMeasuredPresentationFeedbackWhenAvailable()
    {
        var meter = new ViewerPresentation();
        ViewerFpsReading? reading = null;
        for (int i = 0; i <= 180; i++)
            reading = meter.Sample(1 + i / 2, 1 + i, i / 60d);

        Assert.NotNull(reading);
        Assert.Equal(ViewerFpsSource.PresentationFeedback, reading!.Value.Source);
        Assert.Equal(30d, reading.Value.FramesPerSecond, 3);
    }

    /// <summary>Measure delivered images when feedback is absent.</summary>
    [Fact]
    public void FallsBackToActualDeliveredFrames()
    {
        var meter = new ViewerPresentation();
        ViewerFpsReading? reading = null;
        for (int i = 0; i <= 120; i++)
            reading = meter.Sample(0, 1 + i, i / 24d);

        Assert.NotNull(reading);
        Assert.Equal(ViewerFpsSource.DeliveredFrames, reading!.Value.Source);
        Assert.Equal(24d, reading.Value.FramesPerSecond, 3);
    }

    /// <summary>Count each delivered image only once.</summary>
    [Fact]
    public void RepeatedTagsDoNotInflateDeliveredRate()
    {
        var meter = new ViewerPresentation();
        ViewerFpsReading? reading = null;
        for (int i = 0; i <= 480; i++)
            reading = meter.Sample(0, 1 + i / 24, i / 240d);

        Assert.NotNull(reading);
        Assert.Equal(ViewerFpsSource.DeliveredFrames, reading!.Value.Source);
        Assert.Equal(10d, reading.Value.FramesPerSecond, 3);
    }

    /// <summary>Start a clean sample window after playback restarts.</summary>
    [Fact]
    public void ResetDropsPreviousPlaybackWindow()
    {
        var meter = new ViewerPresentation();
        for (int i = 0; i <= 60; i++) meter.Sample(i + 1, i + 1, i / 60d);
        Assert.NotNull(meter.Reading);

        meter.Reset();
        Assert.Null(meter.Reading);
        Assert.Null(meter.Sample(100, 100, 2));
        Assert.Null(meter.Sample(101, 101, 2 + 1 / 60d));
    }

    /// <summary>Expire stale measurements when delivery stops.</summary>
    [Fact]
    public void StaleRateExpiresWithoutNewFrames()
    {
        var meter = new ViewerPresentation();
        for (int i = 0; i <= 60; i++) meter.Sample(i + 1, i + 1, i / 60d);
        Assert.NotNull(meter.Reading);

        Assert.Null(meter.Sample(61, 61, 3));
    }
}
