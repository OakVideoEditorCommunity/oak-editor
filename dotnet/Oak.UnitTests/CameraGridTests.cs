using Oak.Application;
using Quercus;
using Xunit;

public class CameraGridTests
{
    /// <summary>Reject invalid grid dimensions.</summary>
    [Theory]
    [InlineData(0, 1, 1, 1, 1)]
    [InlineData(91, 1, 1, 1, 1)]
    [InlineData(1, 0, 1, 1, 1)]
    [InlineData(1, 161, 1, 1, 1)]
    [InlineData(1, 1, 0, 1, 1)]
    [InlineData(1, 1, 2, 1, 1)]
    [InlineData(1, 1, 1, 0, 1)]
    [InlineData(1, 1, 1, 1, -1)]
    public void RejectsInvalidGeometry(int rows, int columns, int count, int width, int height) =>
        Assert.Throws<ArgumentException>(() => new CameraGrid(rows, columns, count, width, height));

    /// <summary>Exclude unused cells from camera selection.</summary>
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(212.99, 179.99, 0)]
    [InlineData(213, 0, 1)]
    [InlineData(426, 179, 2)]
    [InlineData(0, 180, 3)]
    [InlineData(425.99, 359.99, 4)]
    [InlineData(426, 180, -1)]
    [InlineData(640, 180, -1)]
    [InlineData(10, 360, -1)]
    [InlineData(-1, 10, -1)]
    [InlineData(10, -1, -1)]
    [InlineData(double.NaN, 10, -1)]
    public void HitUsesRasterBoundariesAndIgnoresUnusedCells(double x, double y, int expected) =>
        Assert.Equal(expected, new CameraGrid(2, 3, 5, 1920, 1080).Hit(x, y));

    /// <summary>Preserve tile pixels outside the active border.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeepsSourcePixelsAndDrawsOnlyOneActiveBorder(bool pq)
    {
        var grid = new CameraGrid(1, 2, 2, 1920, 1080);
        Assert.Equal((320, 180), (grid.FrameWidth, grid.FrameHeight));
        var left = new DisplayFrame(320, 180, pq, new float[320 * 180 * 4]);
        var right = left with { Pixels = Enumerable.Repeat(.4f, 320 * 180 * 4).ToArray() };
        var output = grid.Compose([left, right], 1);
        Assert.Equal(pq, output.IsPq);
        Assert.Equal(0f, output.Pixels.Span[0]);
        Assert.Equal(pq ? .508f : 1f, output.Pixels.Span[320 * 4]);
        Assert.Equal(.4f, output.Pixels.Span[(640 * 180 + 400) * 4]);
        Assert.Equal(0f, output.Pixels.Span[(640 * 12 + 400) * 4]);
        Assert.Throws<ArgumentException>(() => grid.Compose([left], 0));
        Assert.Throws<ArgumentException>(() => grid.Compose([left, right], -1));
        Assert.Throws<ArgumentException>(() => grid.Compose([left, right], 2));
        foreach (var bad in new[] { right with { Width = 1 }, right with { Height = 0 },
            right with { IsPq = !pq }, right with { Pixels = ReadOnlyMemory<float>.Empty } })
            Assert.Throws<ArgumentException>(() => grid.Compose([left, bad], 0));
    }
}
