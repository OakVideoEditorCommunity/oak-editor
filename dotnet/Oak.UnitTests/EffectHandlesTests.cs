using Oak.Application;
using Xunit;

namespace Oak.UnitTests;

public sealed class EffectHandlesTests
{
    /// <summary>Anchor default handles to image geometry.</summary>
    [Fact]
    public void DefaultTransformUsesFrameEdgesAndCenter()
    {
        var h = new EffectHandles(false, 101, 51, new Dictionary<string, string>());
        Assert.Equal(9, h.Points.Count);
        Assert.Equal((0d, 0d), h.Points[0]);
        Assert.Equal((101d, 25.5), h.Points[3]);
        Assert.Equal((50.5, 25.5), h.Points[8]);
        Assert.Equal("1.5 1", h.Drag(3, 25.25, 50)["scale_in"]);
        Assert.Empty(h.Drag(3, 0, 70));
        Assert.Empty(h.Drag(8, 0, 0));
    }

    /// <summary>Mirror renderer transform composition order.</summary>
    [Fact]
    public void RotationAndTranslationMatchMatrixGeneratorOrder()
    {
        var values = new Dictionary<string, string>
        {
            ["pos_in"] = "20 -10", ["rot_in"] = "90", ["anchor_in"] = "10 5",
            ["scale_in"] = "2 3", ["uniform_scale_in"] = "true"
        };
        var h = new EffectHandles(false, 200, 100, values);
        Assert.Equal(130, h.Points[8].X, 10);
        Assert.Equal(20, h.Points[8].Y, 10);
        Assert.Equal(130, h.Points[3].X, 10);
        Assert.Equal(220, h.Points[3].Y, 10);
        Assert.Equal("3 3", h.Drag(3, 0, 90)["scale_in"]);
        Assert.Equal("21.25 -12.5", h.Drag(8, 1.25, -2.5)["pos_in"]);
        Assert.Equal("21 -9", h.Drag(8, 1, 1)["pos_in"]);
    }

    /// <summary>Keep independent scales nondegenerate.</summary>
    [Theory]
    [InlineData("false")]
    [InlineData("0")]
    public void IndependentScaleHonoursAxesAndDoesNotCollapse(string flag)
    {
        var h = new EffectHandles(false, 200, 100, new Dictionary<string, string>
            { ["uniform_scale_in"] = flag, ["scale_in"] = "1 2" });
        Assert.Equal((200d, 150d), h.Points[4]);
        Assert.Equal("1.5 2", h.Drag(7, -50, -50)["scale_in"]);
        Assert.Equal("1 1.5", h.Drag(1, -50, 25)["scale_in"]);
        Assert.Equal("2 3", h.Drag(4, 100, 50)["scale_in"]);
        Assert.Equal("0.0001 2", h.Drag(3, -500, 0)["scale_in"]);
    }

    /// <summary>Constrain proportional resizing to the diagonal.</summary>
    [Fact]
    public void UniformCornerDragProjectsOntoDiagonalAndIgnoresPivot()
    {
        var h = new EffectHandles(false, 200, 100, new Dictionary<string, string> { ["anchor_in"] = "-100 -50" });
        Assert.Empty(h.Drag(0, 100, 100));
        Assert.Equal("1.4 1", h.Drag(4, 100, 0)["scale_in"]);
    }

    /// <summary>Measure crop in source units even with automatic fill.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    public void CropUsesSourcePixelsWithOrWithoutFill(string fill)
    {
        var h = new EffectHandles(true, 200, 100, new Dictionary<string, string>
        {
            ["left_in"] = "0.25", ["bottom_in"] = "0.25", ["fill_in"] = fill
        });
        Assert.Equal(8, h.Points.Count);
        Assert.Equal((50d, 0d), h.Points[0]);
        Assert.Equal((125d, 75d), h.Points[5]);
        var corner = h.Drag(2, -50, 50);
        Assert.Equal(2, corner.Count);
        Assert.Equal("0.25", corner["right_in"]);
        Assert.Equal("0.5", corner["top_in"]);
        Assert.Equal("0.75", h.Drag(3, -999, 1)["right_in"]);
        Assert.Equal("0", h.Drag(5, 1, 50)["bottom_in"]);
        Assert.Equal("0.5", h.Drag(7, 50, 20)["left_in"]);
        Assert.Empty(h.Drag(2, 10, -10));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(8, 1, 1));
    }

    /// <summary>Separate recoverable metadata errors from invalid gestures.</summary>
    [Fact]
    public void BadMetadataFallsBackAndInvalidInputIsRejected()
    {
        var values = new Dictionary<string, string> { ["pos_in"] = "bad", ["rot_in"] = "NaN", ["scale_in"] = "Infinity 1" };
        var h = new EffectHandles(false, 20, 10, values);
        Assert.Equal((20d, 10d), h.Points[4]);
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(-1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(1, double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(1, 0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EffectHandles(false, 0, 1, values));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EffectHandles(true, 1, -1, values));
    }
}
