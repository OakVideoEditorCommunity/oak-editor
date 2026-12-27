using Oak.Application;
using Quercus;
using Xunit;

public class LevelTests
{
    /// <summary>Check meter range against fixture levels.</summary>
    [Theory]
    [InlineData(-200, 0)]
    [InlineData(-36, 0)]
    [InlineData(-18, .5)]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    public void Range(double db, double expected) => Assert.Equal(expected, PlaybackLevels.Fraction(db));

    /// <summary>Reject incompatible audio storage.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(1922)]
    public void InvalidBuffer(int count) => Assert.Throws<ArgumentException>(() => StereoPeaks.Analyze(new float[count]));

    /// <summary>Handle missing and partial sample groups.</summary>
    [Fact]
    public void EmptyAndPartial()
    {
        var levels = new PlaybackLevels();
        levels.Append(100, []);
        Assert.Null(levels.Consume(200));
        Assert.Throws<ArgumentException>(() => levels.Append(0, [1]));
    }
}
