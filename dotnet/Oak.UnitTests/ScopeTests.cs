using Oak.Application;
using Quercus;
using Xunit;

public class ScopeTests
{
    /// <summary>Map primary colors to scope bins including chroma limits.</summary>
    [Theory]
    [InlineData(true, 16, 43, 3)]
    [InlineData(false, 13, 45, 4)]
    public void PrimarySignalBinsAndChromaExtremes(bool pq, int red, int green, int blue)
    {
        float[] samples = [1,0,0,1, 0,1,0,1, 0,0,1,1, .5f,.5f,.5f,1];
        var scopes = new VideoScopes(new(2, 2, pq, samples));
        Assert.Equal(pq, scopes.IsPq);
        Assert.Equal(4, scopes.Histogram.Sum());
        foreach (int bin in new[] { red, green, blue, 32 }) Assert.Equal(1, scopes.Histogram[bin]);
        Assert.Equal(1, scopes.Chroma.Take(VideoScopes.Side).Sum());
        Assert.Equal(1, scopes.Chroma.Where((_, i) => i % VideoScopes.Side == VideoScopes.Side - 1).Sum());
        Assert.Equal(2, scopes.Waveform.Where((_, i) => i % VideoScopes.Columns == 0).Sum());
    }

    /// <summary>Skip invalid samples and bound valid outliers.</summary>
    [Fact]
    public void InvalidValuesAreSkippedAndFiniteValuesClamp()
    {
        float[] pixels = [float.NaN,0,0,1, 0,float.PositiveInfinity,0,1, 0,0,float.NegativeInfinity,1,
            float.MaxValue,-float.MaxValue,0,1, -1,-1,-1,1, 2,2,2,1];
        var scopes = new VideoScopes(new(6, 1, true, pixels));
        Assert.Equal(2, scopes.Chroma.Sum());
        Assert.Equal(2, scopes.Waveform.Sum());
        Assert.Equal(1, scopes.Histogram.First());
        Assert.Equal(1, scopes.Histogram.Last());
    }

    /// <summary>Check image shape before analysis.</summary>
    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 1, 0)]
    [InlineData(1, 1, 5)]
    [InlineData(int.MaxValue, int.MaxValue, 4)]
    public void RejectsMalformedBuffers(int width, int height, int length) =>
        Assert.Throws<ArgumentException>(() => new VideoScopes(new(width, height, false, new float[length])));
}
