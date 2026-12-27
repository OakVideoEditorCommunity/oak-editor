using Quercus;
using Xunit;
using Block = Quercus.ClipMove.Span;

public class MoveTests
{
    private static readonly Block[] Items =
    [
        new(1, 10, 5, 10, false, true), new(2, 11, 2, 9, false, true),
        new(3, 10, 18, 23, true, true), new(4, 11, 20, 28, false, false)
    ];

    /// <summary>Build the proposed group move.</summary>
    private static ClipMove Plan(params ulong[] ids) => new(1, new(30, 1), Items, ids);

    /// <summary>Preserve fractional title timing across lanes.</summary>
    [Fact]
    public void FractionalTitleMovesAcrossTracksWithoutRoundingItsSnapshot()
    {
        Rational rate = new(25, 1), boundary = new(241241, 30000);
        TimelineTrack[] tracks =
        [
            new(10, TrackMedia.Video, 0,
                [new(1, "title", new(0, 1), boundary, true),
                 new(2, "next", boundary, new(10, 1), true)], false, false, false),
            new(11, TrackMedia.Video, 1, [], false, false, false)
        ];
        var ids = new HashSet<ulong> { 1, 2 };
        var spans = ClipMove.MoveSpans(tracks, rate, ids);
        Assert.Equal(201L, spans[0].End);
        Assert.Equal(spans[0].End, spans[1].Start);
        Assert.Equal(boundary, spans[0].Exact!.Value.End);
        Assert.NotEqual(spans[0], spans[0] with { Exact = null });
        var plan = new ClipMove(1, rate, spans, ids.ToArray(), tracks: tracks);
        Assert.Equal(0L, plan.Preview(0, 0, 0, new(1, 11)));
        Assert.Equal(0L, plan.Preview(-1, 0, 0, new(2, 11)));
    }

    /// <summary>Apply snapping and clamping to the group as a whole.</summary>
    [Fact]
    public void GroupClampSnapAndCollision()
    {
        var plan = Plan(1, 2, 1);
        Assert.Equal(2, plan.Moving.Count);
        Assert.Equal(0L, plan.Preview(0, 7, 3));
        Assert.Equal(-2L, plan.Preview(-10, 0, 0));
        Assert.Equal(7L, plan.Preview(7, 0, 0));
        Assert.Equal(8L, plan.Preview(7, 0, 1));
        Assert.Equal(6L, plan.Preview(7, 15, 1));
        Assert.Equal(8L, plan.Preview(9, 0, 1));
        Assert.Null(plan.Preview(10, 0, 1));
        Assert.Null(plan.Preview(19, 0, 0));
        Assert.Equal(26L, plan.Preview(26, 0, 0));
        Assert.Null(plan.Preview(long.MaxValue, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.Preview(1, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.Preview(1, 0, -1));
    }

    /// <summary>Validate the destination even on vertical-only moves.</summary>
    [Fact]
    public void TransferChecksDestinationEvenWhenTimeDoesNotChange()
    {
        TimelineTrack[] tracks =
        [
            new(10, TrackMedia.Video, 0, [], false, false, false),
            new(11, TrackMedia.Video, 1, [], false, false, false),
            new(12, TrackMedia.Audio, 0, [], false, false, false),
            new(13, TrackMedia.Video, 2, [], false, false, false) { Locked = true },
            new(14, TrackMedia.Video, 3, [], false, false, false)
        ];
        // Create the destination track layout.
        ClipMove WithTracks(params ulong[] ids) => new(1, new(30, 1), Items, ids, tracks: tracks);
        var single = WithTracks(1);
        Assert.Equal(0L, single.Preview(0, 6, 3, new(1, 14)));
        Assert.Equal(0L, single.Preview(0, 6, 0, new(1, 11)));
        Assert.Equal(4L, single.Preview(4, 6, 0, new(1, 11)));
        Assert.Null(single.Preview(0, 6, 0, new(2, 14)));
        foreach (ulong track in new ulong[] { 12, 13, 99 })
            Assert.Null(single.Preview(0, 6, 0, new(1, track)));
        Assert.Null(WithTracks(1, 2).Preview(5, 6, 0, new(1, 11)));
    }

    /// <summary>Retain lane spacing within a media kind.</summary>
    [Fact]
    public void TransferPreservesSpacingAcrossTracksOfTheSameKind()
    {
        var tracks = Enumerable.Range(0, 3).Select(i => new TimelineTrack((ulong)(10 + i),
            TrackMedia.Video, i, [], false, false, false)).ToArray();
        var plan = new ClipMove(1, new(30, 1), Items[..2], [1, 2], tracks: tracks);
        Assert.Equal(3L, plan.Preview(3, 0, 0, new(1, 11)));
        var dest = plan.Destinations(new(1, 11))!;
        Assert.Equal(11UL, dest[10]);
        Assert.Equal(12UL, dest[11]);
        Assert.Null(plan.Preview(3, 0, 0, new(1, 12)));
    }

    /// <summary>Limit fractional audio occupancy to intersected frames.</summary>
    [Fact]
    public void NonIntegralAudioBlocksOnlyTheFramesItTouches()
    {
        var audio = new TimelineTrack(10, TrackMedia.Audio, 0,
            [new(1, "audio", new(1, 48000), new(102, 100), true)], false, false, false);
        var spans = ClipMove.Spans([audio], new(25, 1), new HashSet<ulong> { 2 });
        Assert.Equal(0L, spans.Single().Start);
        Assert.Equal(26L, spans.Single().End);
        Assert.Throws<InvalidOperationException>(() =>
            ClipMove.Spans([audio], new(25, 1), new HashSet<ulong> { 1 }));
    }

    /// <summary>Reject invalid groups and unsupported subframe input.</summary>
    [Fact]
    public void RejectInvalidGroupsAndSubframes()
    {
        Block first = Items[0];
        foreach (var second in new[] { first with { Id = 5 }, first with { Id = 5, Start = 10 } })
            Assert.Throws<InvalidOperationException>(() => new ClipMove(1, new(30, 1), [first, second], [1, 5]));
        Assert.Throws<InvalidOperationException>(() => Plan());
        Assert.Throws<InvalidOperationException>(() => Plan(1, 3));
        Assert.Throws<InvalidOperationException>(() => Plan(4));
        Assert.Throws<InvalidOperationException>(() => Plan(2, 99));
        // Create a track for movement tests.
        TimelineTrack Track(Rational start) => new(1, TrackMedia.Audio, 0,
            [new(1, "", start, new(1, 1), true)], false, false, false);
        foreach (var start in new Rational[] { default, new(-1, 30), new(1, 90) })
            Assert.Throws<InvalidOperationException>(() => ClipMove.Spans([Track(start)], new(30, 1)));
    }

    [Fact]
    public void IntegralSelectionRejectsOffGridClipsWhileAllowingOffGridNeighbours()
    {
        Rational rate = new(25, 1), boundary = new(241241, 30000);
        TimelineTrack[] tracks =
        [
            new(10, TrackMedia.Video, 0,
                [new(1, "on-grid", new(0, 1), new(2, 1), true),
                 new(2, "off-grid-end", new(2, 1), boundary, true),
                 new(3, "off-grid-start", boundary, new(10, 1), true)], false, false, false),
            new(11, TrackMedia.Audio, 0,
                [new(4, "subframe", new(1, 100), new(2, 100), true)], false, false, false),
            new(12, TrackMedia.Video, 1,
                [new(5, "locked", new(0, 1), new(1, 1), true)], true, false, false)
        ];

        // Moving still accepts fractional clips, while clipboard/duplicate/nest require integral bounds.
        var moveIds = new HashSet<ulong> { 2, 3 };
        var movePlan = new ClipMove(1, rate, ClipMove.MoveSpans(tracks, rate, moveIds), moveIds.ToArray(), tracks: tracks);
        Assert.Equal(2, movePlan.Moving.Count);

        Assert.Equal(new ulong[] { 1 }, EditorSession.IntegralSelection(tracks, rate, [1]));
        foreach (ulong offGrid in new ulong[] { 2, 3, 4 })
        {
            var error = Assert.Throws<InvalidOperationException>(() => EditorSession.IntegralSelection(tracks, rate, [offGrid]));
            Assert.Equal("Off-grid clip", error.Message);
        }
        var mixed = Assert.Throws<InvalidOperationException>(() => EditorSession.IntegralSelection(tracks, rate, [1, 2]));
        Assert.Equal("Off-grid clip", mixed.Message);
        var linkedOffGrid = EditorSession.ResolveSelection(tracks, [1], id => id == 1 ? [4] : []);
        Assert.Throws<InvalidOperationException>(() => EditorSession.IntegralSelection(tracks, rate, linkedOffGrid));
        var unlinkedOnGrid = EditorSession.ResolveSelection(tracks, [1], _ => []);
        Assert.Equal(new ulong[] { 1 }, EditorSession.IntegralSelection(tracks, rate, unlinkedOnGrid));
        Assert.Throws<InvalidOperationException>(() => EditorSession.IntegralSelection(tracks, rate, [5]));
        Assert.Throws<InvalidOperationException>(() => EditorSession.IntegralSelection(tracks, rate, [99]));
    }
}
