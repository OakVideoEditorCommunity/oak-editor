using Oak.Application;
using Quercus;
using Xunit;

public class CompositionRateTests
{
    [Theory]
    [InlineData(60000, 1001, 1198802)]
    [InlineData(24000, 1001, 479521)]
    [InlineData(2997, 50, 1198800)]
    [InlineData(25, 1, 500000)]
    public void PreviewAndExportCoverTheSameLongComposition(int numerator, int denominator, long frames)
    {
        var rate = FrameTime.CompositionRate((double)numerator / denominator);
        Assert.Equal(numerator, rate.Numerator);
        Assert.Equal(denominator, rate.Denominator);
        Assert.Equal(frames, FrameTime.Count(new Rational(20000, 1), rate));
    }

    [Theory]
    [InlineData(30, 1, 2)]
    [InlineData(60000, 1001, 2)]
    [InlineData(24000, 1001, -7)]
    [InlineData(2997, 50, 301)]
    [InlineData(60000, 1001, 1198801)]
    [InlineData(25, 1, 0)]
    public void LayerBoundaryMatchesExactEncoderTime(int numerator, int denominator, int frame)
    {
        var (n, d) = FrameTime.CompositionTime(frame / ((double)numerator / denominator));
        Assert.Equal((long)frame * denominator * d, (long)n * numerator);
    }
}
