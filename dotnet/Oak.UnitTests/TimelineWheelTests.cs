using Oak.Application;
using Xunit;

public sealed class TimelineWheelTests
{
    /// <summary>Route vertical wheel motion according to modifiers.</summary>
    [Theory]
    [InlineData(true, false, false, false, false, -1, 0, 0)]
    [InlineData(false, false, false, false, false, 0, -1, 0)]
    [InlineData(false, false, false, true, false, -1, 0, 0)]
    [InlineData(true, true, false, false, false, 0, -1, 0)]
    [InlineData(false, true, false, true, false, 0, -1, 0)]
    [InlineData(true, false, true, false, false, 0, 0, -1)]
    [InlineData(false, false, false, false, true, 0, 0, -1)]
    public void VerticalInput(bool discrete, bool control, bool alt, bool shift, bool meta,
        double x, double y, double zoom) =>
        Assert.Equal(new TimelineWheel(x, y, zoom), TimelineWheel.Resolve(0, -1, discrete, control, alt, shift, meta));

    /// <summary>Retain two-dimensional touchpad deltas unless explicitly constrained.</summary>
    [Fact]
    public void TouchpadPreservesBothAxesUnlessAModifierSelectsOne()
    {
        Assert.Equal(new TimelineWheel(.25, -.5, 0), TimelineWheel.Resolve(.25, -.5, false, false, false, false, false));
        Assert.Equal(new TimelineWheel(0, -.5, 0), TimelineWheel.Resolve(.25, -.5, false, true, false, false, false));
        Assert.Equal(new TimelineWheel(0, .25, 0), TimelineWheel.Resolve(.25, 0, false, true, false, false, false));
        Assert.Equal(new TimelineWheel(0, 0, .25), TimelineWheel.Resolve(.25, 0, false, false, true, false, false));
    }
}
