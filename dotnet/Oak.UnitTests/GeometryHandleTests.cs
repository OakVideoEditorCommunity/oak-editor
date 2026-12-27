using Oak.Application;
using Xunit;

public sealed class GeometryHandleTests
{
    /// <summary>Preserve the fixed corner during absolute resizing.</summary>
    [Theory]
    [InlineData("text3")]
    [InlineData("text2")]
    [InlineData("shape")]
    public void BoxDragKeepsOppositeCornerAndUsesAbsolutePixels(string kind)
    {
        var values = new Dictionary<string, string> { ["pos_in"] = "10 -5", ["size_in"] = "40 30" };
        var h = new EffectHandles(kind, 200, 100, values);
        Assert.Equal((90d, 30d), h.Points[0]);
        Assert.Equal((130d, 60d), h.Points[4]);
        Assert.Equal("8 0", h.Drag(8, -2, 5)["pos_in"]);
        var resized = h.Drag(0, -5, -10);
        Assert.Equal("45 40", resized["size_in"]);
        Assert.Equal("7.5 -10", resized["pos_in"]);
        Assert.Equal(h.Points[4], h.Repositioned(resized).Points[4]);
        Assert.Equal("1 30", h.Drag(3, -1000, 50)["size_in"]);
        Assert.Empty(h.Drag(3, 0, 5));
    }

    /// <summary>Keep native still dimensions as the scale basis.</summary>
    [Fact]
    public void StillTransformMaintainsNativeBasisAfterPreviewDrag()
    {
        var h = new EffectHandles("transform", 200, 100, new Dictionary<string, string>(), (100, 40));
        Assert.Equal((50d, 30d), h.Points[0]);
        var resize = h.Drag(3, 25, 12);
        Assert.Equal("1.5 1", resize["scale_in"]);
        Assert.Equal((175d, 80d), h.Repositioned(resize).Points[4]);
    }

    /// <summary>Interpret point positions in sequence coordinates.</summary>
    [Theory]
    [InlineData("swirl", "pos_in")]
    [InlineData("position", "offset_in")]
    [InlineData("blur", "radial_center_in")]
    [InlineData("tile", "position_in")]
    [InlineData("ripple", "position_in")]
    [InlineData("ramp", "point1_in")]
    public void PointHandlesUseSequenceOrigin(string kind, string field)
    {
        var h = new EffectHandles(kind, 200, 100, new Dictionary<string, string> { [field] = "2 3" });
        Assert.Equal((102d, 53d), h.Points[^1]);
        Assert.Equal("4 -1", h.Drag(h.Points.Count - 1, 2, -4)[field]);
    }

    /// <summary>Use a separate local origin for each pin.</summary>
    [Theory]
    [InlineData(0, "top_left_in")]
    [InlineData(1, "top_right_in")]
    [InlineData(2, "bottom_right_in")]
    [InlineData(3, "bottom_left_in")]
    public void CornerPinsCenterRelativeToTheirOwnCorner(int index, string field)
    {
        var h = new EffectHandles("cornerpin", 201, 101, new Dictionary<string, string>());
        Assert.Equal("2 -4", h.Drag(index, 2, -4)[field]);
        var target = EffectHandles.CenterOffset(field, 201, 101);
        Assert.Equal((100.5, 50.5), h.Repositioned(h.Drag(index, target.X, target.Y)).Points[index]);
    }

    /// <summary>Resize the checker pattern around a fixed origin.</summary>
    [Fact]
    public void CheckerSizeChangesWithoutMovingOrigin()
    {
        var h = new EffectHandles("checkerboard", 200, 100, new Dictionary<string, string> { ["size_in"] = "20 30" });
        Assert.Equal(8, h.Points.Count);
        Assert.Equal((120d, 80d), h.Points[4]);
        var changed = h.Drag(4, 10, 5);
        Assert.Equal("30 35", changed["size_in"]);
        Assert.Single(changed);
    }
}
