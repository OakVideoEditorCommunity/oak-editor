namespace Oak.Application;

/// <summary>Require sustained low frame rates, ignoring startup and missing measurements.</summary>
public sealed class PlaybackPressure
{
    private double? since;
    public bool Slow { get; private set; }

    public void Reset()
    {
        since = null;
        Slow = false;
    }

    public void Observe(double seconds, double target, ViewerFpsReading? sample)
    {
        if (sample == null || sample.Value.FramesPerSecond >= target * .8)
        {
            Reset();
            return;
        }
        since ??= seconds;
        Slow = seconds - since.Value >= 3;
    }
}
