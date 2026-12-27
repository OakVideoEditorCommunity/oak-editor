namespace Oak.Application;

/// <summary>Pure timing-sample statistics. Inputs are validated and never mutated.</summary>
public static class BenchmarkStatistics
{
    /// <summary>Average frame durations after validating the complete sample set.</summary>
    public static double Mean(ReadOnlySpan<double> samples)
    {
        Validate(samples);
        double sum = 0;
        foreach (double sample in samples) sum += sample;
        return sum / samples.Length;
    }

    /// <summary>Take the midpoint of sorted durations without changing acquisition order.</summary>
    public static double Median(ReadOnlySpan<double> samples)
    {
        double[] sorted = Sorted(samples);
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : sorted[middle - 1] + (sorted[middle] - sorted[middle - 1]) / 2;
    }

    /// <summary>95th percentile using the nearest-rank method.</summary>
    public static double P95(ReadOnlySpan<double> samples) => Percentile(samples, 95);

    /// <summary>Percentile in (0, 100] using the nearest-rank method.</summary>
    public static double Percentile(ReadOnlySpan<double> samples, double percentile)
    {
        if (!double.IsFinite(percentile) || percentile <= 0 || percentile > 100)
            throw new ArgumentOutOfRangeException(nameof(percentile));
        double[] sorted = Sorted(samples);
        int rank = Math.Max(1, (int)Math.Ceiling((decimal)percentile * sorted.Length / 100m));
        return sorted[rank - 1];
    }

    /// <summary>Convert mean milliseconds per frame to throughput rather than averaging instantaneous frame
    /// rates.</summary>
    public static double FramesPerSecond(ReadOnlySpan<double> samples) => 1000 / Mean(samples);

    /// <summary>Copy before sorting so percentile queries leave the caller’s time series intact.</summary>
    private static double[] Sorted(ReadOnlySpan<double> samples)
    {
        Validate(samples);
        double[] sorted = samples.ToArray();
        Array.Sort(sorted);
        return sorted;
    }

    /// <summary>Reject empty or unusable timing samples before computing statistics.</summary>
    private static void Validate(ReadOnlySpan<double> samples)
    {
        if (samples.Length == 0)
            throw new ArgumentException("At least one sample is required.", nameof(samples));
        for (int i = 0; i < samples.Length; i++)
        {
            double sample = samples[i];
            if (!double.IsFinite(sample) || sample < 0)
                throw new ArgumentException(
                    $"Sample at index {i} must be a finite, non-negative number.", nameof(samples));
        }
    }
}
