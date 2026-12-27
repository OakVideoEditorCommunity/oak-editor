using Quercus;

namespace Oak.Application;

/// <summary>Hold precomputed peaks until their audio has reached the output clock.</summary>
public sealed class PlaybackLevels
{
    private readonly Queue<(long End, StereoPeaks Peaks)> pending = new();

    /// <summary>Queue peak windows for interleaved stereo. Start and end positions count sample
    /// pairs.</summary>
    public void Append(long start, ReadOnlySpan<float> samples)
    {
        if (samples.Length % 2 != 0) throw new ArgumentException("Partial stereo frame");
        while (!samples.IsEmpty)
        {
            int length = Math.Min(samples.Length, 2 * StereoPeaks.Frames);
            var peaks = StereoPeaks.Analyze(samples[..length]);
            start = checked(start + length / 2);
            pending.Enqueue((start, peaks));
            samples = samples[length..];
        }
    }

    /// <summary>Advance to the output sample clock and return only the newest fully played window, if
    /// any.</summary>
    public StereoPeaks? Consume(long sample)
    {
        StereoPeaks? last = null;
        while (pending.TryPeek(out var window) && window.End <= sample)
        {
            pending.Dequeue();
            last = window.Peaks;
        }
        return last;
    }

    /// <summary>Map the meter range from −36 dB to 0 dB onto the available height, treating nonfinite input
    /// as silence.</summary>
    public static double Fraction(double db) =>
        double.IsFinite(db) ? Math.Clamp(1 + db / 36, 0, 1) : 0;
}
