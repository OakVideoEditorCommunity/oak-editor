using Oak.Application;
using Xunit;

public class InspectorBoundaryTests
{
    /// <summary>Keep a valid slider interval for missing values.</summary>
    [Fact]
    public void NumericRangeWithNaNValueKeepsFiniteStepAndOrder()
    {
        var floor = InspectorNumericMath.Range(double.NaN, 10, null, false);
        Assert.Equal(10, floor.Minimum);
        Assert.Equal(210, floor.Maximum);
        Assert.Equal(1, floor.Step);
        AssertFiniteStepAndOrder(floor);

        var ceiling = InspectorNumericMath.Range(double.NaN, null, 10, false);
        Assert.Equal(-190, ceiling.Minimum);
        Assert.Equal(10, ceiling.Maximum);
        Assert.Equal(1, ceiling.Step);
        AssertFiniteStepAndOrder(ceiling);

        var equal = InspectorNumericMath.Range(double.NaN, 5, 5, false);
        Assert.Equal(5, equal.Minimum);
        Assert.Equal(5, equal.Maximum);
        Assert.Equal(.001, equal.Step, 12);
        AssertFiniteStepAndOrder(equal);

        var degenerate = InspectorNumericMath.Range(double.NaN, 5, 5, true);
        Assert.Equal(5, degenerate.Minimum);
        Assert.Equal(205, degenerate.Maximum);
        Assert.Equal(1, degenerate.Step);
        AssertFiniteStepAndOrder(degenerate);

        var unbounded = InspectorNumericMath.Range(double.NaN, null, null, false);
        Assert.Equal(-10000, unbounded.Minimum);
        Assert.Equal(10000, unbounded.Maximum);
        Assert.Equal(100, unbounded.Step);
        AssertFiniteStepAndOrder(unbounded);

        var unboundedInteger = InspectorNumericMath.Range(double.NaN, null, null, true);
        Assert.Equal(-100000, unboundedInteger.Minimum);
        Assert.Equal(100000, unboundedInteger.Maximum);
        Assert.Equal(1, unboundedInteger.Step);
        AssertFiniteStepAndOrder(unboundedInteger);

        var nonFiniteBounds = InspectorNumericMath.Range(
            double.NaN, double.NegativeInfinity, double.PositiveInfinity, false);
        Assert.Equal(-10000, nonFiniteBounds.Minimum);
        Assert.Equal(10000, nonFiniteBounds.Maximum);
        Assert.Equal(100, nonFiniteBounds.Step);
        AssertFiniteStepAndOrder(nonFiniteBounds);
    }

    /// <summary>Avoid overflowing the step calculation across extreme bounds.</summary>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.MaxValue)]
    public void NumericRangeWithExtremeSymmetricBoundsKeepsFiniteStep(double value)
    {
        var range = InspectorNumericMath.Range(value, double.MinValue, double.MaxValue, false);
        AssertFiniteStepAndOrder(range);
    }

    /// <summary>Expand a lower-only interval at the numeric limit.</summary>
    [Fact]
    public void NumericRangeFloorOnlyAtExtremeMinimumHasPositiveWidth()
    {
        var range = InspectorNumericMath.Range(double.NaN, double.MaxValue, null, false);
        Assert.Equal(1, range.Step);
        AssertFiniteStepAndOrder(range);
        Assert.True(range.Minimum < range.Maximum);
    }

    /// <summary>Expand an upper-only interval at the numeric limit.</summary>
    [Fact]
    public void NumericRangeCeilingOnlyAtExtremeMaximumHasPositiveWidth()
    {
        var range = InspectorNumericMath.Range(double.NaN, null, double.MinValue, false);
        Assert.Equal(1, range.Step);
        AssertFiniteStepAndOrder(range);
        Assert.True(range.Minimum < range.Maximum);
    }

    /// <summary>Keep integer controls usable at coincident limits.</summary>
    [Fact]
    public void NumericRangeIntegerDegenerateAtExtremeBoundsHasPositiveWidth()
    {
        var range = InspectorNumericMath.Range(double.NaN, double.MaxValue, double.MaxValue, true);
        Assert.Equal(1, range.Step);
        AssertFiniteStepAndOrder(range);
        Assert.True(range.Minimum < range.Maximum);
    }

    /// <summary>Validate both supported color text formats.</summary>
    [Fact]
    public void HexAndTextParsingRejectsInvalidAndNullInput()
    {
        Assert.False(InspectorColorMath.TryParseHex(null, out var hex));
        Assert.Equal(default(RgbaColor), hex);
        Assert.False(InspectorColorMath.TryParseHex("", out _));
        Assert.False(InspectorColorMath.TryParseHex("   ", out _));
        Assert.False(InspectorColorMath.TryParseHex("#1234567", out _));
        Assert.False(InspectorColorMath.TryParseHex("#123456789", out _));
        Assert.False(InspectorColorMath.TryParseHex("123456", out _));
        Assert.False(InspectorColorMath.TryParseHex("#12345G", out _));
        Assert.False(InspectorColorMath.TryParseHex("#GG0000", out _));

        Assert.False(InspectorColorMath.TryParseColor(null, out var text));
        Assert.Equal(default(RgbaColor), text);
        Assert.False(InspectorColorMath.TryParseColor("", out _));
        Assert.False(InspectorColorMath.TryParseColor("   ", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 0", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 0 1 2", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 abc 1", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 NaN 1", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 Infinity 1", out _));
        Assert.False(InspectorColorMath.TryParseColor("-Infinity 0 0 1", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 1e400 1", out _));
        Assert.False(InspectorColorMath.TryParseColor("1 0 0,5 1", out _));

        Assert.True(InspectorColorMath.TryParseColor("  1   0  0.5   1  ", out var spaced));
        Assert.Equal(1, spaced.R);
        Assert.Equal(0, spaced.G);
        Assert.Equal(.5, spaced.B);
        Assert.Equal(1, spaced.A);
    }

    /// <summary>Reject spaces inside color components.</summary>
    [Fact]
    public void HexParsingRejectsEmbeddedWhitespace()
    {
        Assert.False(InspectorColorMath.TryParseHex("#1 2345", out _));
        Assert.False(InspectorColorMath.TryParseHex("#1234 5", out _));
        Assert.False(InspectorColorMath.TryParseHex("# 12345", out _));
    }

    /// <summary>Make invalid channel formatting predictable.</summary>
    [Fact]
    public void NonFiniteColorClampsAndFormatsDeterministically()
    {
        var nonFinite = new RgbaColor(
            double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.NaN);
        var clamped = InspectorColorMath.Clamp(nonFinite);
        Assert.Equal(0, clamped.R);
        Assert.Equal(0, clamped.G);
        Assert.Equal(0, clamped.B);
        Assert.Equal(0, clamped.A);
        Assert.Equal("#00000000", InspectorColorMath.FormatHex(nonFinite));

        var mixed = new RgbaColor(-1, .25, 2, double.NaN);
        var mixedClamped = InspectorColorMath.Clamp(mixed);
        Assert.Equal(0, mixedClamped.R);
        Assert.Equal(.25, mixedClamped.G);
        Assert.Equal(1, mixedClamped.B);
        Assert.Equal(0, mixedClamped.A);
        Assert.Equal("#0040FF00", InspectorColorMath.FormatHex(mixed));
    }

    /// <summary>Prevent invalid channels from corrupting wheel geometry.</summary>
    [Fact]
    public void ColorToWheelWithNonFiniteChannelsStaysFinite()
    {
        var colors = new[]
        {
            new RgbaColor(double.NaN, 0, 0, 1),
            new RgbaColor(0, double.PositiveInfinity, 0, 1),
            new RgbaColor(0, 0, double.NegativeInfinity, 1),
            new RgbaColor(double.NaN, double.NaN, double.NaN, 1)
        };
        foreach (var color in colors)
        {
            var position = InspectorColorMath.ColorToWheel(color);
            Assert.True(double.IsFinite(position.Angle));
            Assert.True(double.IsFinite(position.Radius));
            Assert.InRange(position.Radius, 0, 1);
        }
    }

    /// <summary>Return bounded channels for invalid wheel input.</summary>
    [Fact]
    public void WheelToColorWithNonFiniteParametersStaysFiniteAndInRange()
    {
        var inputs = new (double Angle, double Radius)[]
        {
            (double.NaN, 1),
            (0, double.NaN),
            (double.PositiveInfinity, 1),
            (0, double.PositiveInfinity),
            (double.NegativeInfinity, 1),
            (0, double.NegativeInfinity)
        };
        foreach (var (angle, radius) in inputs)
        {
            var color = InspectorColorMath.WheelToColor(angle, radius);
            Assert.True(double.IsFinite(color.R));
            Assert.True(double.IsFinite(color.G));
            Assert.True(double.IsFinite(color.B));
            Assert.InRange(color.R, 0, 1);
            Assert.InRange(color.G, 0, 1);
            Assert.InRange(color.B, 0, 1);
            Assert.Equal(1, color.A);
        }
    }

    /// <summary>Limit saturation to the wheel disk.</summary>
    [Fact]
    public void WheelRadiusIsClampedToUnitInterval()
    {
        var neutral = InspectorColorMath.WheelToColor(120, -2);
        Assert.Equal(.5, neutral.R, 10);
        Assert.Equal(.5, neutral.G, 10);
        Assert.Equal(.5, neutral.B, 10);

        var green = InspectorColorMath.WheelToColor(120, 2);
        Assert.Equal(0, green.R, 10);
        Assert.Equal(1, green.G, 10);
        Assert.Equal(0, green.B, 10);
    }

    /// <summary>Center the control when its geometry is invalid.</summary>
    [Fact]
    public void InvalidGeometryReturnsNeutralPosition()
    {
        var sizes = new (double Width, double Height)[]
        {
            (0, 84),
            (84, 0),
            (-1, 84),
            (84, -1),
            (double.NaN, 84),
            (84, double.NaN),
            (double.PositiveInfinity, 84),
            (84, double.PositiveInfinity),
            (double.PositiveInfinity, double.PositiveInfinity)
        };
        foreach (var (width, height) in sizes)
        {
            var position = InspectorColorMath.PointToWheel(42, 42, width, height);
            Assert.Equal(new WheelPosition(0, 0), position);
        }
    }

    /// <summary>Prevent invalid pointer values from escaping conversion.</summary>
    [Fact]
    public void PointToWheelWithNonFiniteCoordinatesStaysFinite()
    {
        var points = new[]
        {
            (double.NaN, 42d),
            (42d, double.NaN),
            (double.NaN, double.NaN)
        };
        foreach (var (x, y) in points)
        {
            var position = InspectorColorMath.PointToWheel(x, y, 84, 84);
            Assert.True(double.IsFinite(position.Angle));
            Assert.True(double.IsFinite(position.Radius));
            Assert.InRange(position.Angle, 0, 360);
            Assert.InRange(position.Radius, 0, 1);
        }
    }

    /// <summary>Check the primary colors at sector anchors.</summary>
    [Theory]
    [InlineData(0, 1, 0, 0)]
    [InlineData(30, 1, .5, 0)]
    [InlineData(60, 1, 1, 0)]
    [InlineData(90, .5, 1, 0)]
    [InlineData(120, 0, 1, 0)]
    [InlineData(150, 0, 1, .5)]
    [InlineData(180, 0, 1, 1)]
    [InlineData(210, 0, .5, 1)]
    [InlineData(240, 0, 0, 1)]
    [InlineData(270, .5, 0, 1)]
    [InlineData(300, 1, 0, 1)]
    [InlineData(330, 1, 0, .5)]
    [InlineData(360, 1, 0, 0)]
    [InlineData(-60, 1, 0, 1)]
    [InlineData(420, 1, 1, 0)]
    [InlineData(720, 1, 0, 0)]
    public void HueSectorsMapToExpectedPureColors(
        double angle, double red, double green, double blue)
    {
        var color = InspectorColorMath.WheelToColor(angle, 1);
        Assert.InRange(color.R, 0, 1);
        Assert.InRange(color.G, 0, 1);
        Assert.InRange(color.B, 0, 1);
        Assert.Equal(red, color.R, 10);
        Assert.Equal(green, color.G, 10);
        Assert.Equal(blue, color.B, 10);
        Assert.Equal(1, color.A);
    }

    /// <summary>Preserve boundary hues across conversion.</summary>
    [Fact]
    public void HueSectorBoundariesRoundTripThroughWheel()
    {
        for (int angle = 0; angle < 360; angle += 60)
        {
            var color = InspectorColorMath.WheelToColor(angle, 1);
            var position = InspectorColorMath.ColorToWheel(color);
            Assert.Equal(angle, position.Angle, 8);
            Assert.Equal(1, position.Radius, 8);
        }
    }

    /// <summary>Require ordered limits and a usable finite increment.</summary>
    private static void AssertFiniteStepAndOrder(NumericSliderRange range)
    {
        Assert.True(double.IsFinite(range.Step));
        Assert.True(range.Step > 0);
        Assert.True(double.IsFinite(range.Minimum));
        Assert.True(double.IsFinite(range.Maximum));
        Assert.True(range.Minimum <= range.Maximum);
    }
}
