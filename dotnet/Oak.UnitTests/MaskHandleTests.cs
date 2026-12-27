using Oak.Application;
using Xunit;

namespace Oak.UnitTests;

public sealed class MaskHandleTests
{
    /// <summary>Build a vertex parameter set.</summary>
    private static Dictionary<string, string> Values(params string[] points) =>
        points.Select((p, i) => (Key: $"points_in[{i}]", Value: p))
            .ToDictionary(x => x.Key, x => x.Value);

    /// <summary>Map centered mask points to screen space.</summary>
    [Fact]
    public void VerticesUseCentreOriginWithUpwardY()
    {
        var h = new EffectHandles("mask", 200, 100,
            Values("0 0", "10 20", "-10 -20", "30 0"));
        Assert.True(h.Closed);
        Assert.Equal(4, h.Points.Count);
        Assert.Equal((100d, 50d), h.Points[0]);
        Assert.Equal((110d, 30d), h.Points[1]);
        Assert.Equal((90d, 70d), h.Points[2]);
        Assert.Equal((130d, 50d), h.Points[3]);
    }

    /// <summary>Convert pointer Y when dragging any vertex.</summary>
    [Fact]
    public void DragMovesArbitraryVertexAndFlipsScreenY()
    {
        var h = new EffectHandles("mask", 200, 100,
            Values("0 0", "10 20", "-10 -20"));
        var changed = h.Drag(1, 5, -7);
        Assert.Single(changed);
        Assert.Equal("15 27", changed["points_in[1]"]);
        Assert.Equal((115d, 23d), h.Repositioned(Values("0 0", changed["points_in[1]"], "-10 -20")).Points[1]);
        Assert.Equal("0 2", h.Drag(0, 0, -2)["points_in[0]"]);
        Assert.Equal("-12 -20", h.Drag(2, -2, 0)["points_in[2]"]);
        Assert.Empty(h.Drag(0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(3, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(-1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(0, double.NaN, 0));
    }

    /// <summary>Stop at the first missing point or native vertex limit.</summary>
    [Fact]
    public void VerticesAreContiguousAndCappedAtSixtyFour()
    {
        var gap = new Dictionary<string, string>
        {
            ["points_in[0]"] = "0 0", ["points_in[1]"] = "1 0", ["points_in[2]"] = "0 1",
            ["points_in[4]"] = "9 9"
        };
        Assert.Equal(3, new EffectHandles("mask", 100, 100, gap).Points.Count);

        var many = Values(Enumerable.Range(0, 70).Select(i => $"{i} 0").ToArray());
        var h = new EffectHandles("mask", 100, 100, many);
        Assert.Equal(64, h.Points.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(64, 1, 1));
    }

    /// <summary>Require a drawable shape before exposing handles.</summary>
    [Fact]
    public void TooFewVerticesYieldNoHandles()
    {
        var h = new EffectHandles("mask", 100, 100, Values("0 0", "1 1"));
        Assert.Empty(h.Points);
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Drag(0, 1, 1));
    }

    /// <summary>Recover missing geometry at the center.</summary>
    [Fact]
    public void MalformedCoordinateFallsBackToOrigin()
    {
        var h = new EffectHandles("mask", 100, 100, Values("bad", "1 nope", "0 0"));
        Assert.Equal((50d, 50d), h.Points[0]);
        Assert.Equal((51d, 50d), h.Points[1]);
        Assert.Equal("2 3", h.Drag(0, 2, -3)["points_in[0]"]);
    }
}
