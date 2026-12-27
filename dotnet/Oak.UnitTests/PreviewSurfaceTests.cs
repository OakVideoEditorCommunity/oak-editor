using Oak.Application;
using Quercus;
using Xunit;

public class PreviewSurfaceTests
{
    /// <summary>Let demand rendering recover missed prefetch positions.</summary>
    [Theory]
    [InlineData(4, 10, false)]
    [InlineData(9, 10, false)]
    [InlineData(10, 10, true)]
    [InlineData(11, 10, true)]
    [InlineData(12, 10, false)]
    public void PrefetchLeavesLateFramesToDemandRendering(long tail, long clock, bool expected) =>
        Assert.Equal(expected, PreviewSurface.CanPrefetchAfter(tail, clock, 12));

    /// <summary>Bound queued frames by floating-point image size.</summary>
    [Theory]
    [InlineData(1920, 1080, 10)]
    [InlineData(3840, 2160, 10)]
    [InlineData(4096, 2160, 10)]
    [InlineData(4320, 7680, 2)]
    [InlineData(7680, 7680, 1)]
    public void BoundedF32Lookahead(int width, int height, int depth) =>
        Assert.Equal(depth, PreviewSurface.PrefetchDepth(width, height));

    /// <summary>Reject invalid prefetch dimensions.</summary>
    [Fact]
    public void InvalidLookaheadSize() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PreviewSurface.PrefetchDepth(0, 1080));

    /// <summary>Check initial preview resolution.</summary>
    [Theory]
    [InlineData(1920, 1080, false, 1)]
    [InlineData(1080, 1920, false, 1)]
    [InlineData(1280, 720, false, 1)]
    [InlineData(1921, 1080, false, 2)]
    [InlineData(1081, 1920, false, 2)]
    [InlineData(3840, 2160, false, 2)]
    [InlineData(3840, 2160, true, 1)]
    public void DefaultResolution(int width, int height, bool proxy, int expected) =>
        Assert.Equal(expected, PreviewSurface.DefaultDivisor(width, height, proxy));

    /// <summary>Preserve exact source geometry during resolution changes.</summary>
    [Theory]
    [InlineData(1920, 1080, 1, 1920, 1080)]
    [InlineData(1920, 1080, 2, 960, 540)]
    [InlineData(1920, 1080, 4, 480, 270)]
    [InlineData(1921, 1081, 2, 961, 541)]
    [InlineData(1921, 1081, 4, 481, 271)]
    [InlineData(1081, 1921, 2, 541, 961)]
    [InlineData(1, 1, 4, 1, 1)]
    [InlineData(7680, 4320, 1, 7680, 4320)]
    [InlineData(4320, 7680, 1, 4320, 7680)]
    public void ResolutionUsesExactSourceDimensions(int w, int h, int divisor, int rw, int rh) =>
        Assert.Equal((rw, rh), PreviewSurface.Size(w, h, divisor));

    /// <summary>Validate preview allocation dimensions.</summary>
    [Theory]
    [InlineData(0, 1080, 1)]
    [InlineData(1920, 0, 1)]
    [InlineData(7681, 4320, 1)]
    [InlineData(4320, 7681, 1)]
    [InlineData(1920, 1080, 3)]
    public void RejectsInvalidRenderSizes(int w, int h, int divisor) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PreviewSurface.Size(w, h, divisor));

    /// <summary>Account for DPI when matching physical pixels.</summary>
    [Fact]
    public void NativeSizeUsesPhysicalPixelsAtEveryDpi()
    {
        Assert.Equal((1920d, 1080d), PreviewSurface.LogicalSize(1920, 1080, 1));
        Assert.Equal((960d, 540d), PreviewSurface.LogicalSize(1920, 1080, 2));
        Assert.Equal((1280d, 720d), PreviewSurface.LogicalSize(1920, 1080, 1.5));
        Assert.Equal((320.5, 480.5), PreviewSurface.LogicalSize(641, 961, 2));
    }

    /// <summary>Require usable display scaling.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void RejectsInvalidDesktopScaling(double scaling) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PreviewSurface.LogicalSize(1920, 1080, scaling));

    /// <summary>Preserve packed pixel values during exact preview.</summary>
    [Theory]
    [InlineData(1, 2, false)]
    [InlineData(641, 357, true)]
    [InlineData(357, 641, false)]
    public void ExactPreviewKeepsOriginalPixelsWithoutPadding(int w, int h, bool pq)
    {
        var frame = new DisplayFrame(w, h, pq, new float[w * h * 4]);
        Assert.Same(frame, PreviewSurface.Exact(frame, w, h));
    }

    /// <summary>Check packed shape before exact presentation.</summary>
    [Theory]
    [InlineData(2, 1, 1, 1, 8)]
    [InlineData(1, 2, 1, 1, 8)]
    [InlineData(1, 1, 1, 1, 5)]
    public void ExactPreviewRejectsPaddedOrMalformedFrames(int w, int h, int ew, int eh, int length) =>
        Assert.Throws<ArgumentException>(() => PreviewSurface.Exact(new(w, h, false, new float[length]), ew, eh));

    /// <summary>Avoid resampling a fully occupied camera grid.</summary>
    [Fact]
    public void CompleteGridKeepsOriginalPixels()
    {
        var frame = new DisplayFrame(640, 360, true, new float[640 * 360 * 4]);
        Assert.Same(frame, PreviewSurface.Center(frame));
    }

    /// <summary>Keep empty grid regions black without altering populated channels.</summary>
    [Theory]
    [InlineData(1, 2, false)]
    [InlineData(640, 357, true)]
    [InlineData(639, 360, false)]
    public void GridPreservesEveryChannelAndLeavesUnusedRowsAndColumnsBlack(int w, int h, bool pq)
    {
        var pixels = new float[w * h * 4];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = i + 1;
        var frame = PreviewSurface.Center(new(w, h, pq, pixels));
        Assert.Equal((640, 360, pq, 640 * 360 * 4), (frame.Width, frame.Height, frame.IsPq, frame.Pixels.Length));
        int left = (640 - w) / 2, top = (360 - h) / 2;
        for (int y = 0; y < 360; y++)
        {
            var row = frame.Pixels.Span.Slice(y * 640 * 4, 640 * 4);
            if (y < top || y >= top + h) Assert.False(row.ContainsAnyExcept(0f));
            else
            {
                Assert.False(row[..(left * 4)].ContainsAnyExcept(0f));
                Assert.True(row.Slice(left * 4, w * 4).SequenceEqual(pixels.AsSpan((y - top) * w * 4, w * 4)));
                Assert.False(row[((left + w) * 4)..].ContainsAnyExcept(0f));
            }
        }
    }

    /// <summary>Validate every tile before native access.</summary>
    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(641, 1, 2564)]
    [InlineData(1, 361, 1444)]
    [InlineData(640, 360, 1)]
    [InlineData(1, 1, 5)]
    public void GridRejectsMalformedFramesBeforeNativeUpload(int w, int h, int length) =>
        Assert.Throws<ArgumentException>(() => PreviewSurface.Center(new(w, h, false, new float[length])));
}
