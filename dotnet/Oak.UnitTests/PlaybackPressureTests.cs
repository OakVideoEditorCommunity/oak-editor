using Oak.Application;
using Xunit;

public class PlaybackPressureTests
{
    [Fact]
    public void OnlySustainedDecodeLoadWithSlowPlaybackTriggersAdvice()
    {
        var pressure = new PlaybackPressure();
        bool Slow() => pressure.Observe(1, 16, 800000, 16, 30);
        Assert.False(Slow());
        Assert.False(Slow());
        Assert.False(pressure.Observe(1, 16, 10000, 16, 30));
        Assert.False(Slow());
        Assert.False(pressure.Observe(1, 30, 900000, 29.97, 30));
        Assert.False(pressure.Observe(1, 16, 900000, null, 30));
        Assert.False(pressure.Observe(4, 16, 3500000, 5, 30));
        Assert.False(Slow());
        Assert.False(Slow());
        Assert.True(Slow());
        Assert.False(Slow());
    }
}
