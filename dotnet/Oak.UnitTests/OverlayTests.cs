using Oak.Application;
using Quercus;
using Xunit;

public class OverlayTests
{
    /// <summary>Check contrast against a black overlay background.</summary>
    [Theory]
    [InlineData(true, 1, .5080784)]
    [InlineData(true, .5, .440282)]
    [InlineData(false, .5, .735357)]
    [InlineData(false, 1, 1)]
    public void WhiteOnBlack(bool pq, float alpha, float expected)
    {
        float[] source = new float[36];
        var result = OverlayComposite.Apply(new(3, 3, pq, source), [alpha, alpha, alpha, alpha], 1, 1);
        Assert.All(source, x => Assert.Equal(0, x));
        var pixels = result.Pixels.Span;
        for (int i = 0; i < pixels.Length; i++)
            Assert.Equal(i == 19 ? alpha : i is >= 16 and < 19 ? expected : 0, pixels[i], 5);
    }

    /// <summary>Map overlay time through the clip offset and speed.</summary>
    [Theory]
    [InlineData(1, false, 7)]
    [InlineData(2, false, 9)]
    [InlineData(0, false, 5)]
    [InlineData(.5, true, 14)]
    public void ClipOffsetAndSpeed(double speed, bool reverse, double expected) =>
        Assert.Equal(expected, new EditorSession.EffectClock(3, 5, 10, speed, reverse).At(5));

    /// <summary>Check primary color conversion and invalid input handling.</summary>
    [Fact]
    public void RedPrimaryAndInvalidSamples()
    {
        DisplayFrame source = new(2, 1, true, new float[] { 0,0,0,1, .9f,.8f,.7f,1 });
        var result = OverlayComposite.Apply(source, [1,0,float.NaN,1, 1,1,1,float.NaN], 2, 1);
        var p = result.Pixels.Span;
        Assert.True(p[0] > p[1] && p[1] > p[2] && p[2] > 0);
        Assert.True(p[4..].SequenceEqual(source.Pixels.Span[4..]));
        Assert.Throws<ArgumentException>(() => OverlayComposite.Apply(source, [], 0, 0));
        Assert.Throws<ArgumentException>(() => OverlayComposite.Apply(source, [], 2, 1));
        Assert.Throws<ArgumentException>(() => OverlayComposite.Apply(source, new float[12], 3, 1));
        Assert.Throws<ArgumentException>(() => OverlayComposite.Apply(source with { Width = 4 }, new float[4], 1, 1));
    }
}
