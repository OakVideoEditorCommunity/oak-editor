using Oak.Application;
using Quercus;
using Xunit;

public class EyedropperColorMathTests
{
    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, 1)]
    [InlineData(.02, .4, .86)]
    public void CaptionPickerPreservesSrgbBytesAndAlpha(double r, double g, double b)
    {
        var sample = EyedropperColorMath.SdrSrgbToAcesCg(r, g, b, .25);
        Assert.Equal(InspectorColorMath.FormatHex(new RgbaColor(r,g,b,.25), true),
            InspectorColorMath.FormatHex(EyedropperColorMath.ToSrgb(sample), true));
    }

    /// <summary>Map logical view coordinates into raster pixels.</summary>
    [Theory]
    [InlineData(0, 0, 200, 100, 20, 10, 0, 0)]
    [InlineData(50, 50, 200, 100, 20, 10, 5, 5)]
    [InlineData(199.999, 99.999, 200, 100, 20, 10, 19, 9)]
    [InlineData(48, 27, 96, 54, 192, 108, 96, 54)]
    public void PixelMappingUsesLogicalViewerGeometry(double x, double y, double width, double height,
        int pixelWidth, int pixelHeight, int column, int row)
    {
        Assert.True(EyedropperColorMath.TryPixel(x, y, width, height, pixelWidth, pixelHeight,
            out int actualColumn, out int actualRow));
        Assert.Equal((column, row), (actualColumn, actualRow));
    }

    /// <summary>Exclude empty margins from sampling.</summary>
    [Theory]
    [InlineData(-.01, 20, 200, 100)]
    [InlineData(200, 20, 200, 100)]
    [InlineData(20, -.01, 200, 100)]
    [InlineData(20, 100, 200, 100)]
    [InlineData(20, 20, 0, 100)]
    [InlineData(double.NaN, 20, 200, 100)]
    public void PixelMappingRejectsLetterboxAndInvalidGeometry(double x, double y, double width, double height) =>
        Assert.False(EyedropperColorMath.TryPixel(x, y, width, height, 20, 10, out _, out _));

    /// <summary>Preserve neutral values during SDR conversion.</summary>
    [Fact]
    public void SdrSrgbUsesTheSdrEotfAndPreservesNeutralScale()
    {
        var white = EyedropperColorMath.SdrSrgbToAcesCg(1, 1, 1, .25);
        Assert.Equal(1, white.R, 8);
        Assert.Equal(1, white.G, 8);
        Assert.Equal(1, white.B, 8);
        Assert.Equal(.25, white.A);

        var grey = EyedropperColorMath.SdrSrgbToAcesCg(.5, .5, .5);
        Assert.Equal(.21404114048223255, grey.R, 10);
        Assert.Equal(grey.R, grey.G, 10);
        Assert.Equal(grey.R, grey.B, 10);

        var red = EyedropperColorMath.SdrSrgbToAcesCg(1, 0, 0);
        Assert.Equal(.6130974, red.R, 5);
        Assert.Equal(.07019372, red.G, 5);
        Assert.Equal(.02061559, red.B, 5);
    }

    /// <summary>Retain values above SDR white during PQ conversion.</summary>
    [Fact]
    public void PqUsesBt2020AndDoesNotClipHdr()
    {
        const double pq100Nits = .508078421517399;
        var white = EyedropperColorMath.PqBt2020ToAcesCg(pq100Nits, pq100Nits, pq100Nits, .5);
        Assert.Equal(100d / 203, white.R, 7);
        Assert.Equal(100d / 203, white.G, 7);
        Assert.Equal(100d / 203, white.B, 7);
        Assert.Equal(.5, white.A);

        const double pq1000Nits = .7518270962470419;
        var hdr = EyedropperColorMath.PqBt2020ToAcesCg(pq1000Nits, pq1000Nits, pq1000Nits);
        Assert.Equal(1000d / 203, hdr.R, 6);
        Assert.Equal(1000d / 203, hdr.G, 6);
        Assert.Equal(1000d / 203, hdr.B, 6);
    }

    /// <summary>Interpret packed channels using frame metadata.</summary>
    [Fact]
    public void DisplayFrameSelectsTheTransferAndReadsPackedPixels()
    {
        var sdr = new DisplayFrame(2, 1, false,
            new float[] { 1, 0, 0, 1, .5f, .5f, .5f, .75f });
        Assert.Equal(EyedropperColorMath.SdrSrgbToAcesCg(.5, .5, .5, .75),
            EyedropperColorMath.ColorAt(sdr, 1, 0));

        const float pq100Nits = .508078421517399f;
        var pq = new DisplayFrame(1, 1, true,
            new float[] { pq100Nits, pq100Nits, pq100Nits, 1 });
        var color = EyedropperColorMath.ColorAt(pq, 0, 0);
        Assert.Equal(100d / 203, color.R, 6);
        Assert.Equal(100d / 203, color.G, 6);
        Assert.Equal(100d / 203, color.B, 6);
        Assert.Throws<ArgumentOutOfRangeException>(() => EyedropperColorMath.ColorAt(pq, 1, 0));
    }
}
