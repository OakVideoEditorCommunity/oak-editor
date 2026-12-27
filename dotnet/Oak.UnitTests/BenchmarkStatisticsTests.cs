using Oak.Application;
using Xunit;

public class BenchmarkStatisticsTests
{
    /// <summary>Compute the mean independently of benchmark length.</summary>
    [Theory]
    [InlineData(new[] { 4.0 }, 4.0)]
    [InlineData(new[] { 1.0, 3.0 }, 2.0)]
    [InlineData(new[] { 1.0, 2.0, 6.0 }, 3.0)]
    [InlineData(new[] { 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0 }, 4.0)]
    public void MeanSupportsArbitrarySampleCounts(double[] samples, double expected) =>
        Assert.Equal(expected, BenchmarkStatistics.Mean(samples), 12);

    /// <summary>Use both center samples for even runs.</summary>
    [Theory]
    [InlineData(new[] { 7.0 }, 7.0)]
    [InlineData(new[] { 1.0, 3.0 }, 2.0)]
    [InlineData(new[] { 3.0, 1.0 }, 2.0)]
    [InlineData(new[] { 1.0, 2.0, 100.0 }, 2.0)]
    [InlineData(new[] { 1.0, 2.0, 3.0, 4.0 }, 2.5)]
    [InlineData(new[] { 4.0, 1.0, 3.0, 2.0 }, 2.5)]
    [InlineData(new[] { 1.0, 1.0, 1.0, 9.0 }, 1.0)]
    [InlineData(new[] { 1.0, 2.0, 3.0, 4.0, 5.0, 6.0 }, 3.5)]
    public void MedianAveragesTheTwoMiddleValuesForEvenCounts(double[] samples, double expected) =>
        Assert.Equal(expected, BenchmarkStatistics.Median(samples), 12);

    /// <summary>Use nearest-rank latency at the 95th percentile.</summary>
    [Theory]
    [InlineData(1, 1.0)]
    [InlineData(2, 2.0)]
    [InlineData(20, 19.0)]
    [InlineData(21, 20.0)]
    [InlineData(48, 46.0)]
    [InlineData(100, 95.0)]
    [InlineData(101, 96.0)]
    public void P95UsesNearestRankForEverySampleCount(int count, double expected)
    {
        var samples = Enumerable.Range(1, count).Select(i => (double)i).ToArray();
        Assert.Equal(expected, BenchmarkStatistics.P95(samples));
        Assert.Equal(expected, BenchmarkStatistics.Percentile(samples, 95));
    }

    /// <summary>Preserve chronological sample order for later analysis.</summary>
    [Fact]
    public void StatisticsDoNotMutateTheOriginalSamples()
    {
        double[] samples = [9, 1, 5, 3, 7, 2];
        double[] original = (double[])samples.Clone();

        _ = BenchmarkStatistics.Mean(samples);
        _ = BenchmarkStatistics.Median(samples);
        _ = BenchmarkStatistics.P95(samples);
        _ = BenchmarkStatistics.Percentile(samples, 50);
        _ = BenchmarkStatistics.FramesPerSecond(samples);

        Assert.Equal(original, samples);
    }

    /// <summary>Convert average frame time from milliseconds to throughput.</summary>
    [Fact]
    public void FramesPerSecondUsesMeanSampleMilliseconds()
    {
        Assert.Equal(250, BenchmarkStatistics.FramesPerSecond([2, 4, 6]), 12);
    }

    /// <summary>Require at least one sample.</summary>
    [Fact]
    public void RejectsEmptyAndNullSamples()
    {
        double[] empty = [];
        double[]? missing = null;
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Mean(empty));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Median(empty));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.P95(empty));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Percentile(empty, 95));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.FramesPerSecond(empty));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Median(missing!));
    }

    /// <summary>Report bad samples instead of biasing statistics.</summary>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.001)]
    public void RejectsInvalidSamplesInsteadOfIgnoringThem(double invalid)
    {
        double[] samples = [1, invalid, 2];
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Mean(samples));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Median(samples));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.P95(samples));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Percentile(samples, 50));
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.FramesPerSecond(samples));
    }

    /// <summary>Keep percentile selection inside its defined range.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void RejectsInvalidPercentiles(double percentile) =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => BenchmarkStatistics.Percentile([1, 2, 3], percentile));
}
