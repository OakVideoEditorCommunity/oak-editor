using Oak.Application;
using Xunit;

public class InspectorControlMathTests
{
    /// <summary>Match wheel colors with Rust behavior.</summary>
    [Fact]
    public void WheelMappingMatchesRustReference()
    {
        var neutral = InspectorColorMath.WheelToColor(0, 0);
        Assert.Equal(.5, neutral.R, 10);
        Assert.Equal(.5, neutral.G, 10);
        Assert.Equal(.5, neutral.B, 10);
        Assert.Equal(new WheelPosition(0, 0), InspectorColorMath.ColorToWheel(neutral));

        var red = InspectorColorMath.WheelToColor(0, 1);
        Assert.Equal(1, red.R, 10);
        Assert.Equal(0, red.G, 10);
        Assert.Equal(0, red.B, 10);

        var tint = InspectorColorMath.WheelToColor(200, .6);
        var position = InspectorColorMath.ColorToWheel(tint);
        Assert.Equal(200, position.Angle, 0);
        Assert.Equal(.6, position.Radius, 3);
        for (int angle = 0; angle < 360; angle += 15)
        {
            var color = InspectorColorMath.WheelToColor(angle, 1);
            Assert.InRange(color.R, 0, 1);
            Assert.InRange(color.G, 0, 1);
            Assert.InRange(color.B, 0, 1);
            Assert.Equal(1, color.A);
        }
    }

    /// <summary>Account for downward screen Y in pointer conversion.</summary>
    [Theory]
    [InlineData(63, 42, 0, .5)]
    [InlineData(42, 21, 90, .5)]
    [InlineData(21, 42, 180, .5)]
    [InlineData(42, 63, 270, .5)]
    [InlineData(126, 42, 0, 1)]
    public void PointerMappingUsesScreenCoordinates(double x, double y, double angle, double radius)
    {
        var position = InspectorColorMath.PointToWheel(x, y, 84, 84);
        Assert.Equal(angle, position.Angle, 8);
        Assert.Equal(radius, position.Radius, 8);
    }

    /// <summary>Preserve color through both input formats.</summary>
    [Fact]
    public void HexAndParameterTextRoundTrip()
    {
        Assert.True(InspectorColorMath.TryParseHex("#FF0080", out var rgb));
        Assert.Equal(1, rgb.R);
        Assert.Equal(0, rgb.G);
        Assert.Equal(128 / 255d, rgb.B, 10);
        Assert.Equal(1, rgb.A);
        Assert.Equal("#FF0080", InspectorColorMath.FormatHex(rgb));

        Assert.True(InspectorColorMath.TryParseHex(" #12345678 ", out var rgba));
        Assert.Equal("#12345678", InspectorColorMath.FormatHex(rgba));
        Assert.False(InspectorColorMath.TryParseHex("123456", out _));
        Assert.False(InspectorColorMath.TryParseHex("#12345", out _));
        Assert.False(InspectorColorMath.TryParseHex("#GG0000", out _));

        Assert.True(InspectorColorMath.TryParseColor("1 0 0.125 0.5", out var color));
        Assert.Equal("1 0 0.125 0.5", InspectorColorMath.FormatColor(color));
        Assert.False(InspectorColorMath.TryParseColor("1 0 0", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 NaN 1", out _));
    }

    /// <summary>Keep stepped edits inside their declared domain.</summary>
    [Fact]
    public void NumericRangesRespectBoundsAndKeepValuesOnGrid()
    {
        var bounded = InspectorNumericMath.Range(.875, 0, 1, false);
        Assert.Equal(0, bounded.Minimum);
        Assert.Equal(1, bounded.Maximum);
        Assert.Equal(.875 / 175, bounded.Step, 12);
        Assert.Equal(175, (.875 - bounded.Minimum) / bounded.Step, 12);

        var integer = InspectorNumericMath.Range(500, 0, 100, true);
        Assert.Equal(0, integer.Minimum);
        Assert.Equal(500, integer.Maximum);
        Assert.Equal(1, integer.Step);
        var inverted = InspectorNumericMath.Range(2, 10, -10, true);
        Assert.Equal(-10, inverted.Minimum);
        Assert.Equal(10, inverted.Maximum);

        var floor = InspectorNumericMath.Range(72, 1, null, false);
        Assert.Equal(1, floor.Minimum);
        Assert.Equal(1, floor.Step);
        Assert.Equal(201, floor.Maximum);
        Assert.Equal(0, (72 - floor.Minimum) % floor.Step, 12);

        var ceiling = InspectorNumericMath.Range(0, null, 10, false);
        Assert.Equal(10, ceiling.Maximum);
        Assert.True(ceiling.Minimum <= 0);
        Assert.Equal(0, (0 - ceiling.Minimum) % ceiling.Step, 8);

        var wide = InspectorNumericMath.Range(2, null, null, false);
        Assert.Equal(-10000, wide.Minimum);
        Assert.Equal(10000, wide.Maximum);
        Assert.Equal(0, (2 - wide.Minimum) % wide.Step, 8);
        var ignored = InspectorNumericMath.Range(1, double.NaN, double.PositiveInfinity, false);
        Assert.Equal(wide.Minimum, ignored.Minimum);
        Assert.Equal(wide.Maximum, ignored.Maximum);
    }

    /// <summary>Use direct entry for radius parameters.</summary>
    [Theory]
    [InlineData("radius_in")]
    [InlineData("blur_radius_in")]
    [InlineData("corner_radius_in")]
    public void SliderRangeOmitsRadiusFields(string fieldId)
    {
        Assert.Null(InspectorNumericMath.SliderRange(fieldId, 10, 0, 100, false));
    }

    /// <summary>Avoid building sliders from sentinel bounds.</summary>
    [Fact]
    public void SliderRangeOmitsEnormousSentinelRanges()
    {
        Assert.Null(InspectorNumericMath.SliderRange("width_in", 0, 0, float.MaxValue, false));
        Assert.Null(InspectorNumericMath.SliderRange(
            "width_in", 0, double.MinValue, double.MaxValue, false));
        Assert.Null(InspectorNumericMath.SliderRange("width_in", 0, 0, 1000001, false));
    }

    /// <summary>Keep normal bounded controls draggable.</summary>
    [Fact]
    public void SliderRangeRetainsOrdinaryNumericFields()
    {
        var bounded = InspectorNumericMath.SliderRange("width_in", .875, 0, 1, false);
        Assert.NotNull(bounded);
        Assert.Equal(0, bounded.Value.Minimum);
        Assert.Equal(1, bounded.Value.Maximum);
        Assert.Equal(.875 / 175, bounded.Value.Step, 12);

        Assert.NotNull(InspectorNumericMath.SliderRange("radius_in_x", 10, 0, 100, false));
        Assert.Null(InspectorNumericMath.SliderRange("width_in", 0, 0, 1000000, false));
        Assert.Null(InspectorNumericMath.SliderRange("width_in", 2, null, null, false));
    }

    /// <summary>Respect native grading component order.</summary>
    [Theory]
    [InlineData("ocio_grading_primary_exposure")]
    [InlineData("ocio_grading_primary_offset")]
    [InlineData("ocio_grading_primary_contrast")]
    [InlineData("OCIO_NAMESPACE_grading_primary_brightness")]
    [InlineData("OCIO_NAMESPACE_grading_primary_contrast")]
    [InlineData("OCIO_NAMESPACE_grading_primary_gamma")]
    public void OcioComponentsFollowEngineMasterFirstOrder(string id)
    {
        Assert.Equal(new[] { "总控", "红", "绿", "蓝" }, InspectorNumericMath.ComponentLabels(id, 4, true));
        Assert.Equal(new[] { "Master", "Red", "Green", "Blue" }, InspectorNumericMath.ComponentLabels(id, 4, false));
    }

    /// <summary>Preserve HDR headroom and plug-in-defined bounds.</summary>
    [Fact]
    public void GradingRangesRespectHdrAndPluginOwnership()
    {
        const string prefix = "org.olivevideoeditor.Olive.";
        var black = InspectorNumericMath.SliderRange("blackpoint_in", 0, null, null, false, prefix + "grade");
        Assert.Equal(-.25, black!.Value.Minimum);
        Assert.Equal(1, black.Value.Maximum);
        Assert.Null(InspectorNumericMath.SliderRange("whitepoint_in", 12, null, null, false, prefix + "grade"));
        Assert.Null(Quercus.ParameterLimits.For("example.plugin", "contrast_in"));
        Assert.Null(Quercus.ParameterLimits.For(prefix + "basiclight", "contrast_in"));
        Assert.True(Quercus.ParameterLimits.For(prefix + "grade", "whitepoint_in")!.Value.Maximum >= 12);
        Assert.True(Quercus.ParameterLimits.For(prefix + "OCIO_NAMESPACEgradingtransformlog", "OCIO_NAMESPACE_grading_primary_pivot")!.Value.Minimum < -.2);
        Assert.Equal(new[] { "X", "Y" }, InspectorNumericMath.ComponentLabels("pos_in", 2, true));
        Assert.Equal(new[] { "Width", "Height" }, InspectorNumericMath.ComponentLabels("size_in", 2, false));
        Assert.Equal(new[] { "Red", "Green", "Blue" }, InspectorNumericMath.ComponentLabels("wb_gain_in", 3, false));
    }
}
