using Oak.Application;
using Quercus;
using Xunit;

public class ThumbnailTests
{
    /// <summary>Fit thumbnails without distorting the source.</summary>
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

    /// <summary>Validate pixel shape and bound packed channels.</summary>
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
