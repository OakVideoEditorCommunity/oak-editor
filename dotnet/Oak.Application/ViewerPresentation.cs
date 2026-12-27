namespace Oak.Application;

public enum ViewerFpsSource { PresentationFeedback, DeliveredFrames }

public readonly record struct ViewerFpsReading(ViewerFpsSource Source, double FramesPerSecond);

public sealed partial class ViewerPresentation
{
    private const double WindowSeconds = 1;
    private const double MinimumSpanSeconds = .25;
    private const double RefreshSeconds = .25;
    private readonly Track presentation = new(), delivered = new();
    private double lastElapsed = double.NaN, nextRefresh = double.NaN;

    public ViewerFpsReading? Reading { get; private set; }

    /// <summary>Forget both measurement windows when the playback clock changes epoch.</summary>
    public void Reset()
    {
        presentation.Reset();
        delivered.Reset();
        Reading = null;
        lastElapsed = nextRefresh = double.NaN;
    }

    /// <summary>Prefer compositor feedback and fall back to delivered frames. Refresh the displayed
    /// estimate at most four times per second.</summary>
    public ViewerFpsReading? Sample(long presentationTag, long deliveredTag, double elapsedSeconds, long presentationCount = 0)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds));
        if (elapsedSeconds < lastElapsed) Reset();
        lastElapsed = elapsedSeconds;
        presentation.Observe(presentationTag, elapsedSeconds, presentationCount);
        delivered.Observe(deliveredTag, elapsedSeconds);
        if (elapsedSeconds < nextRefresh) return Reading;
        nextRefresh = elapsedSeconds + RefreshSeconds;

        double? presentedRate = presentation.Measure(elapsedSeconds);
        double? deliveredRate = delivered.Measure(elapsedSeconds);
        Reading = presentedRate is double presented ? new(ViewerFpsSource.PresentationFeedback, presented) :
            deliveredRate is double deliveredFps ? new(ViewerFpsSource.DeliveredFrames, deliveredFps) : null;
        return Reading;
    }

    private sealed class Track
    {
        private readonly Queue<(double Time, long Total)> arrivals = new();
        private long previousTag, previousCount;
        private bool initialized;
        private double last;
        private long total;

        /// <summary>Discard the baseline as well as arrivals so a new counter starts without a spurious
        /// jump.</summary>
        public void Reset()
        {
            arrivals.Clear();
            previousTag = previousCount = 0;
            initialized = false;
            total = 0;
            last = 0;
        }

        /// <summary>Record distinct positive tags and use the compositor count to recover presentations
        /// between UI samples.</summary>
        public void Observe(long tag, double elapsedSeconds, long count = 0)
        {
            // The compositor can report multiple frames between two UI ticks.
            // Never infer the count from tag gaps: discarded frames also have tags.
            long delta = count - previousCount;
            if (delta < 0 || delta > 512) Reset();
            previousCount = count;
            if (!initialized)
            {
                initialized = true;
                previousTag = tag;
                return;
            }
            if (tag <= 0 || tag == previousTag) return;
            previousTag = tag;
            // The first observation in the window is a baseline. Counting
            // its whole batch would inflate the measured interval.
            total += Math.Max(1, delta);
            arrivals.Enqueue((elapsedSeconds, total));
            last = elapsedSeconds;
        }

        /// <summary>Measure the slope between actual arrivals over the last second, withholding estimates
        /// below a quarter second.</summary>
        public double? Measure(double elapsedSeconds)
        {
            while (arrivals.TryPeek(out var first) && elapsedSeconds - first.Time > WindowSeconds)
                arrivals.Dequeue();
            if (arrivals.Count < 2) return null;
            double span = last - arrivals.Peek().Time;
            return span >= MinimumSpanSeconds ? (total - arrivals.Peek().Total) / span : null;
        }
    }
}
