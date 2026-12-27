using Quercus;
using Xunit;

public class TrackTests
{
    /// <summary>Build a timeline block with exact timing.</summary>
    private static TimelineBlock Block(ulong id = 1, bool clip = true) =>
        new(id, "Clip", new(1001, 30000), new(1001, 10000), clip);

    /// <summary>Test edit decisions at touching intervals.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    public void ExactBoundaries(int index, bool expected) =>
        Assert.Equal(expected, Block().Spans(new(index * 1001, 30000)));

    /// <summary>Preserve time comparisons across wide products.</summary>
    [Fact]
    public void ProductsWiderThanInt64()
    {
        var block = new TimelineBlock(7, "", new(long.MaxValue - 2, long.MaxValue),
            new(long.MaxValue, long.MaxValue), true);
        Assert.True(block.Spans(new(long.MaxValue - 1, long.MaxValue)));
    }

    /// <summary>Allow fractional selection while requiring available linked partners.</summary>
    [Fact]
    public void SelectionIgnoresFrameGridButRejectsLockedOrMissingPartners()
    {
        TimelineTrack[] tracks =
        [
            new(3, TrackMedia.Video, 0, [Block(10), Block(11, false)], false, false, false),
            new(4, TrackMedia.Audio, 0, [Block(12) with { Start = new(1, 48000) }], false, false, false),
            new(5, TrackMedia.Video, 1, [Block(13)], true, false, false),
            new(6, TrackMedia.Subtitle, 0, [Block(14)], false, false, false)
        ];
        Assert.Equal([10UL], EditorSession.ResolveSelection(tracks, [10], _ => []));
        Assert.Equal([10UL, 12UL], EditorSession.ResolveSelection(tracks, [10, 10],
            id => id == 10 ? [12] : [10]).Order());
        Assert.Throws<InvalidOperationException>(() => EditorSession.ResolveSelection(tracks, [], _ => []));
        foreach (ulong id in new ulong[] { 11, 13, 14, 99 })
            Assert.Throws<InvalidOperationException>(() => EditorSession.ResolveSelection(tracks, [10], _ => [id]));
    }

    /// <summary>Preserve relative track gaps when retargeting a paste.</summary>
    [Fact]
    public void PastePreservesGapsFromTheLowestMatchingTrack()
    {
        TimelineTrack[] tracks =
        [
            new(4, TrackMedia.Audio, 3, [], false, false, false),
            new(3, TrackMedia.Audio, 2, [], true, false, false),
            new(2, TrackMedia.Audio, 1, [], false, false, false),
            new(1, TrackMedia.Audio, 0, [], false, false, false),
            new(5, TrackMedia.Video, 0, [], false, false, false)
        ];
        QuercusClipboardClip[] clips =
        [
            new() { kind = (int)TrackMedia.Audio, track_index = 3, length_ts = 10 },
            new() { kind = (int)TrackMedia.Video, track_index = 0, length_ts = 10 },
            new() { kind = (int)TrackMedia.Audio, track_index = 1, length_ts = 10 }
        ];
        // A2 and A4 straddle a locked lane. Shifting to A1 instead lands on it.
        Assert.Equal(2UL, EditorSession.ValidatePaste(tracks, clips, 0, 2));
        Assert.Throws<InvalidOperationException>(() => EditorSession.ValidatePaste(tracks, clips, 0, 1));
        Assert.Throws<InvalidOperationException>(() => EditorSession.ValidatePaste(tracks, clips, 0, 4));
    }

    /// <summary>Check each pasted endpoint after lane translation.</summary>
    [Fact]
    public void PasteChecksEndFrameOfEveryRetargetedClip()
    {
        TimelineTrack[] tracks = [new(1, TrackMedia.Audio, 0, [], false, false, false)];
        QuercusClipboardClip[] clips =
        [
            new() { kind = (int)TrackMedia.Audio, length_ts = 1 },
            new() { kind = (int)TrackMedia.Audio, start_ts = 1, length_ts = 1 }
        ];
        Assert.Throws<OverflowException>(() => EditorSession.ValidatePaste(tracks, clips, long.MaxValue - 1, 1));
    }

    /// <summary>Restrict operations to editable targeted media.</summary>
    [Fact]
    public void OnlyUnlockedTargetedMediaClips()
    {
        TimelineTrack[] tracks =
        [
            new(3, TrackMedia.Video, 0, [Block(10), Block(11, false)], false, false, false),
            new(4, TrackMedia.Audio, 0, [Block(12)], false, true, false),
            new(5, TrackMedia.Video, 1, [Block(13)], true, false, false),
            new(6, TrackMedia.Subtitle, 0, [Block(14)], false, false, false),
            new(7, TrackMedia.Audio, 1, [Block(15)], false, false, true),
        ];
        var point = new Rational(1001, 15000);
        Assert.Empty(EditorSession.TargetClips(tracks, new HashSet<ulong>(), point));
        Assert.Equal([10UL, 12UL], EditorSession.TargetClips(tracks, new HashSet<ulong> { 3, 4, 5, 6, 9 }, point));
    }
}
