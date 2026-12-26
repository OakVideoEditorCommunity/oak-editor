using Oak.Application;
using Quercus;
using Xunit;

public class ThumbnailTests
{
    [Fact]
    public void FitKeepsAspectInsideStrip()
    {
        Assert.Equal((96, 48), ThumbnailPixels.Fit(64, 32));
        Assert.Equal((24, 48), ThumbnailPixels.Fit(32, 64));
        Assert.Equal((192, 1), ThumbnailPixels.Fit(65536, 1));
        Assert.Equal((1, 48), ThumbnailPixels.Fit(1, 65536));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThumbnailPixels.Fit(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThumbnailPixels.Fit(1, -1));
    }

    [Fact]
    public void PackedRowsMatchScalarIncludingTailAndInvalidChannels()
    {
        float[] values = [float.NaN, float.NegativeInfinity, float.PositiveInfinity, -1f,
            0f, .5f, 1f, 2f, .125f, .75f, .376f];
        var pixels = Enumerable.Range(0, 4 * 37).Select(i => values[i % values.Length]).ToArray();
        var result = ThumbnailPixels.Pack(new DisplayFrame(37, 1, false, pixels));
        for (int i = 0; i < result.Length; i++)
        {
            var one = new DisplayFrame(1, 1, false, pixels.AsMemory(i * 4, 4));
            Assert.Equal(ThumbnailPixels.Pack(one)[0], result[i]);
        }
    }

    [Fact]
    public void BgraClampAndShape()
    {
        var frame = new DisplayFrame(2, 1, false, new float[] { 1.1f, .5f, -.1f, 1, float.NaN, 0, 1, 1 });
        Assert.Equal(new int[] { unchecked((int)0xffff8000), unchecked((int)0xff0000ff) }, ThumbnailPixels.Pack(frame));
        foreach (var bad in new[] { frame with { Width = 0 }, frame with { Height = 0 },
            frame with { Width = 3 }, frame with { IsPq = true } })
            Assert.Throws<InvalidDataException>(() => ThumbnailPixels.Pack(bad));
    }
}
