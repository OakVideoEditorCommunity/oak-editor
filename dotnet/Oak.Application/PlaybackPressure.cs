namespace Oak.Application;

/// <summary>Require sustained missed deadlines and real decoder work. Parallel
/// decoder times can overlap, so this is a hint, not a bottleneck attribution.</summary>
public sealed class PlaybackPressure
{
    private int slowIntervals;

    public bool Observe(double seconds, long decoded, long microseconds, double? actual, double target)
    {
        if (seconds is < .5 or > 2 || decoded < 2 || microseconds < seconds * 600_000 ||
            target <= 0 || actual is null || actual >= target * .8)
        {
            slowIntervals = 0;
            return false;
        }
        return ++slowIntervals == 3;
    }
}
