using Quercus;
using Xunit;
using Block = Quercus.ClipMove.Span;

public class TrimTests
{
    private static readonly Block[] Pair = [new(1, 10, 10, 20, false, true), new(2, 11, 10, 20, false, true)];

    /// <summary>Compute a proposed trim for the fixture.</summary>
    private static ClipTrim Trim(bool head, long room, params Block[] rest)
    {
        Block[] blocks = [..Pair, ..rest];
        var group = new ClipMove(1, new(30, 1), blocks, [1, 2]);
        return new(group, blocks, head, room);
    }

    /// <summary>Create source media with a fractional boundary.</summary>
    [Theory]
    [InlineData(1, 1, 29, 30)]
    [InlineData(1001, 1000, 30, 30)]
    [InlineData(0, 1, 0, 0)]
    public void FractionalSource(long n, long d, long floor, long ceil)
    {
        Assert.Equal(floor, EditorSession.SourceFrames(new(n, d), new(30000, 1001)));
        Assert.Equal(ceil, EditorSession.SourceFrames(new(n, d), new(30000, 1001), new Rational(0, 1)));
    }

    /// <summary>Subtract consumed media from tail availability.</summary>
    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 29)]
    [InlineData(60, 0)]
    [InlineData(61, 0)]
    public void TailCountsOnlyRemainingMedia(long ticks, long expected) =>
        Assert.Equal(expected, EditorSession.SourceFrames(new(1, 1), new(30, 1), new Rational(ticks, 60)));

    /// <summary>Respect shared headroom and source start.</summary>
    [Fact]
    public void HeadBoundedByBothTracksAndMedia()
    {
        var head = Trim(true, 12, new Block(3, 11, 1, 6, false, true));
        Assert.Equal(6, head.Preview(-4, 0, 0));
        Assert.Equal(19, head.Preview(25, 18, 0));
        Assert.Equal(18, head.Preview(17, 18, 1));
        Assert.Equal(6, head.Preview(7, 5, 1));
        Assert.Equal(8, Trim(true, 2).Earliest);
        Assert.Equal(0, Trim(true, 15).Earliest);
    }

    /// <summary>Respect shared tailroom and source end.</summary>
    [Fact]
    public void TailBoundedByBothTracksAndMedia()
    {
        var tail = Trim(false, 8, new Block(3, 10, 24, 30, false, true));
        Assert.Equal(24, tail.Preview(23, 0, 1));
        Assert.Equal(11, tail.Preview(0, 1, 0));
        Assert.Equal(20, tail.Preview(20, 35, 5));
        Assert.Equal(22, Trim(false, 2).Latest);
        Assert.Equal(20, Trim(false, 0).Latest);
        Assert.Throws<ArgumentOutOfRangeException>(() => tail.Preview(1, 1, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Trim(true, -1));
        Assert.Throws<InvalidOperationException>(() => Trim(false, 1, new Block(4, 11, 17, 21, false, false)));
    }

    /// <summary>Check trim eligibility for offset linked edges.</summary>
    [Fact]
    public void MisalignedLinkedEdgeCannotTrim()
    {
        Block[] blocks = [Pair[0], Pair[1] with { Start = 11 }];
        var group = new ClipMove(1, new(30, 1), blocks, [1, 2]);
        Assert.Throws<InvalidOperationException>(() => new ClipTrim(group, blocks, true, 2));
        Assert.Equal(20, new ClipTrim(group, blocks, false, 2).Original);
    }

    /// <summary>Use the correct source endpoint for reverse playback.</summary>
    [Theory]
    [InlineData(2, false, true, 5)]
    [InlineData(2, false, false, 15)]
    [InlineData(0.5, false, true, 10)]
    [InlineData(1, true, false, 10)]
    [InlineData(1, true, true, 10)]
    public void RetimedHandlesFollowThePlaybackDirection(double speed, bool reverse, bool head, long frames)
    {
        Assert.Equal(frames, EditorSession.TrimRoom(Pair[0], new(10, 1), new(1, 1), new(6, 1), speed, reverse, head));
    }
}
