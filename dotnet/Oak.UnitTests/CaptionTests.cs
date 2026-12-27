using Quercus;
using Xunit;

public class CaptionTests
{
    private static Captions Empty => Captions.Decode("""{"tracks":[]}"""u8);

    /// <summary>Apply an entire transcript without replacing unrelated tracks.</summary>
    [Fact]
    public void TranscriptIsAtomicAndRetainsExistingTracks()
    {
        var before = Empty.AddTrack("Keep").Insert(0, 1, 4, "before");
        var result = before.AddTranscript("Speech", "zh", [(0, 3, "早"), (3, 6, "好")]);
        Assert.Single(before.Tracks);
        Assert.Equal(before.Tracks[0].Id, result.Tracks[0].Id);
        Assert.Equal("zh", result.Tracks[1].Language);
        Assert.Equal(["早", "好"], result.Tracks[1].Cues.Select(c => c.Text));
        Assert.Throws<InvalidOperationException>(() => before.AddTranscript("Speech", "en", [(1, 4, "a"), (3, 6, "b")]));
        Assert.Throws<ArgumentException>(() => before.AddTranscript("Speech", "en", []));
        Assert.Throws<ArgumentException>(() => before.AddTranscript("Speech", "en", [(1, 2, " ")]));
    }

    /// <summary>Validate the full selection before removing cues.</summary>
    [Fact]
    public void RemoveAcrossTracksPreservesUnselectedCuesAndRejectsStaleOrLockedIds()
    {
        var doc = Empty.AddTrack("A").AddTrack("B").Insert(0, 0, 1, "keep")
            .Insert(0, 1, 2, "first").Insert(0, 3, 4, "second").Insert(1, 0, 3, "other");
        var ids = doc.Tracks.SelectMany(t => t.Cues).Skip(1).Select(c => c.Id).ToArray();
        var after = doc.RemoveCues(ids);
        Assert.Equal("keep", Assert.Single(after.Tracks[0].Cues).Text);
        Assert.Empty(after.Tracks[1].Cues);
        Assert.Throws<InvalidOperationException>(() => after.RemoveCues(ids));
        Assert.Throws<InvalidOperationException>(() => doc.Configure(1, true, true, 1).RemoveCues(ids));
        Assert.Equal(3, doc.Tracks[0].Cues.Count);
    }

    /// <summary>Release occupied intervals before relocating a cue group.</summary>
    [Fact]
    public void GroupTransferVacatesSourcesBeforeOverwritingAndKeepsIdentities()
    {
        var doc = Empty.AddTrack("A").AddTrack("B").AddTrack("C")
            .Insert(0, 0, 8, "one").Insert(1, 2, 9, "two").Insert(2, 0, 20, "three");
        var ids = doc.Tracks.Take(2).Select(t => t.Cues.Single().Id).ToHashSet();
        var moved = doc.MoveCues(ids, 2, 1);
        Assert.Empty(moved.Tracks[0].Cues);
        Assert.Equal(doc.Tracks[0].Cues.Single().Id, moved.Tracks[1].Cues.Single().Id);
        Assert.Equal(doc.Tracks[1].Cues.Single().Id, moved.Tracks[2].Cues[1].Id);
        Assert.Equal([0L, 4, 11], moved.Tracks[2].Cues.Select(c => c.Start));
        Assert.Throws<InvalidOperationException>(() => doc.Configure(2, true, true, 1).MoveCues(ids, 2, 1));
    }

    /// <summary>Retain word timing relative to each split part.</summary>
    [Fact]
    public void SplitRespectsTargetsLocksAndRelativeWordOffsets()
    {
        var doc = Empty.AddTrack("A").AddTrack("B").AddTrack("C")
            .Insert(0, 5, 15, "one").Insert(1, 5, 15, "two").Insert(2, 5, 15, "three")
            .Configure(2, true, true, 1);
        var json = System.Text.Json.Nodes.JsonNode.Parse(doc.Encode())!;
        json["tracks"]![0]!["cues"]![0]!["words"] = System.Text.Json.Nodes.JsonNode.Parse(
            """[{"start":0,"end":2},{"start":2,"end":6},{"start":6,"end":10}]""");
        doc = Captions.Decode(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()));
        Assert.Same(doc, doc.SplitAt([0], 5));
        Assert.Same(doc, doc.SplitAt([0], 15));
        var next = doc.SplitAt([0, 0, 2], 9);
        Assert.Single(next.Tracks[1].Cues);
        Assert.Single(next.Tracks[2].Cues);
        var parts = next.Tracks[0].Cues;
        Assert.Equal(doc.Tracks[0].Cues.Single().Id, parts[0].Id);
        Assert.NotEqual(parts[0].Id, parts[1].Id);
        var cues = System.Text.Json.Nodes.JsonNode.Parse(next.Encode())!["tracks"]![0]!["cues"]!;
        Assert.Equal(4, (int)cues[0]!["words"]![1]!["end"]!);
        Assert.Equal(0, (int)cues[1]!["words"]![0]!["start"]!);
        Assert.Equal(2, (int)cues[1]!["words"]![1]!["start"]!);
    }

    /// <summary>Respect track targeting and locks in range edits.</summary>
    [Theory]
    [InlineData(true, 4, 7, 9)]
    [InlineData(false, 7, 10, 12)]
    public void LiftOrExtractOnlyAffectsTargetedEditableCues(bool ripple, long right, long end, long tail)
    {
        var doc = Empty.AddTrack("A").AddTrack("B").AddTrack("C").Insert(0, 2, 10, "split")
            .Insert(0, 12, 14, "tail").Insert(1, 3, 6, "untargeted").Insert(2, 3, 6, "locked")
            .Configure(2, true, true, 1);
        var targets = new HashSet<int> { 0, 2 };
        Assert.Same(doc, doc.DeleteRange(targets, 20, 25, ripple));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.DeleteRange(targets, 4, 4, ripple));
        var result = doc.DeleteRange(targets, 4, 7, ripple);
        var cues = result.Tracks[0].Cues;
        Assert.Equal(4, cues[0].End);
        Assert.Equal((right, end), (cues[1].Start, cues[1].End));
        Assert.Equal(tail, cues[2].Start);
        Assert.Equal(doc.Tracks[1].Cues, result.Tracks[1].Cues);
        Assert.Equal(doc.Tracks[2].Cues, result.Tracks[2].Cues);
    }

    /// <summary>Use cue identity independently of row order.</summary>
    [Fact]
    public void ReviseAndRemoveById()
    {
        var original = Empty.AddTrack("A").Insert(0, 0, 3, "left").Insert(0, 3, 6, "right");
        var id = original.Tracks[0].Cues[0].Id;
        var moved = original.Revise(0, id, 6, 8, "new");
        Assert.Equal(new CaptionCue(id, 6, 8, "new"), moved.Tracks[0].Cues[1]);
        Assert.Equal("right", moved.Remove(0, id).Tracks[0].Cues.Single().Text);
        Assert.Equal("left", original.Tracks[0].Cues[0].Text);
        Assert.Throws<InvalidOperationException>(() => original.Revise(0, id, 2, 4, "overlap"));
        Assert.Throws<ArgumentException>(() => original.Remove(0, Guid.Empty));
        Assert.Throws<ArgumentException>(() => original.Revise(0, Guid.Empty, 0, 3, "bad"));
        var locked = original.Configure(0, true, true, 7);
        Assert.Throws<InvalidOperationException>(() => locked.Remove(0, id));
        Assert.Throws<InvalidOperationException>(() => locked.Revise(0, id, 0, 3, "bad"));
    }

    /// <summary>Keep metadata isolated from external mutation.</summary>
    [Fact]
    public void ProtectCueMetadata()
    {
        var doc = Empty.AddTrack("A").Insert(0, 1, 4, "test");
        var id = doc.Tracks[0].Cues.Single().Id;
        var json = System.Text.Json.Nodes.JsonNode.Parse(doc.Encode())!;
        var cue = json["tracks"]![0]!["cues"]![0]!;
        // Read the resulting caption state.
        Captions Read() => Captions.Decode(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()));
        cue["actor"] = "Alice";
        cue["spans"] = System.Text.Json.Nodes.JsonNode.Parse("[{}]");
        Assert.Throws<InvalidOperationException>(() => Read().Revise(0, id, 1, 4, "edit"));
        Assert.Contains("Alice", System.Text.Encoding.UTF8.GetString(Read().Revise(0, id, 4, 8, "test").Encode()));
        cue["words"] = System.Text.Json.Nodes.JsonNode.Parse("[{}]");
        Assert.Throws<InvalidOperationException>(() => Read().Revise(0, id, 1, 5, "test"));
    }

    /// <summary>Check the permitted layout range.</summary>
    [Fact]
    public void TrackLayoutBounds()
    {
        var original = Empty.AddTrack("A").AddTrack("B");
        var layout = new CaptionLayout(0, -1, 1, 1, 0, .499);
        var next = Captions.Decode(original.Position(0, 2, layout).Encode());
        Assert.Equal(layout, next.Layout(0));
        Assert.Equal(original.Layout(1), next.Layout(1));
        Assert.Equal(2, next.Tracks[0].Anchor);
        Assert.Throws<InvalidOperationException>(() => next.Configure(0, true, true, 2).Position(0, 2, layout));
        foreach (var invalid in new[]
        {
            layout with { Alignment = -1 }, layout with { Alignment = 3 }, layout with { X = double.NaN },
            layout with { X = -1.1 }, layout with { X = 1.1 }, layout with { Y = double.PositiveInfinity },
            layout with { Y = -1.1 }, layout with { Width = 0 }, layout with { Width = 1.1 },
            layout with { MarginX = -.1 }, layout with { MarginX = .5 }, layout with { MarginY = -.1 },
            layout with { MarginY = .5 }
        }) Assert.Throws<ArgumentOutOfRangeException>(() => next.Position(0, 1, invalid));
    }

    /// <summary>Allow touching intervals without merging them.</summary>
    [Fact]
    public void AdjacentCuesAreSortedAndIndependent()
    {
        var start = Empty.AddTrack("中文", "zh-Hans").AddTrack("English", "en", 1);
        var result = start.Insert(0, 3, 5, "二").Insert(0, 0, 3, "一").Insert(1, 1, 4, "😀");
        Assert.Empty(start.Tracks[0].Cues);
        var copy = Captions.Decode(result.Encode());
        Assert.Equal(["一", "二"], copy.Tracks[0].Cues.Select(c => c.Text));
        Assert.Equal(result.Tracks[1].Cues.Single(), copy.Tracks[1].Cues.Single());
        Assert.Equal(1, copy.Tracks[1].Anchor);
        Assert.Equal(7, copy.Tracks[0].Anchor);
        Assert.NotEqual(copy.Tracks[0].Id, copy.Tracks[1].Id);
    }

    /// <summary>Reject intersecting cue intervals.</summary>
    [Theory]
    [InlineData(0, 4)]
    [InlineData(3, 4)]
    [InlineData(2, 9)]
    [InlineData(4, 6)]
    public void RejectOverlap(long start, long end) =>
        Assert.Throws<InvalidOperationException>(() => Empty.AddTrack("A").Insert(0, 3, 5, "A").Insert(0, start, end, "B"));

    /// <summary>Permit visibility changes without allowing edits to locked content.</summary>
    [Fact]
    public void LockedTrackAllowsVisibilityAndUnlockOnly()
    {
        var doc = Empty.AddTrack("A").Configure(0, true, true, 0);
        Assert.Throws<InvalidOperationException>(() => doc.Configure(0, true, false, 8));
        Assert.Throws<InvalidOperationException>(() => doc.Insert(0, 0, 1, "B"));
        var hidden = doc.Configure(0, false, false, 0);
        Assert.False(hidden.Tracks[0].Visible);
        Assert.True(doc.Tracks[0].Visible);
        Assert.Equal(8, hidden.Configure(0, false, false, 8).Tracks[0].Anchor);
    }

    /// <summary>Retain fields untouched by the editor.</summary>
    [Fact]
    public void KeepUneditedMetadata()
    {
        var doc = Captions.Decode("""{"tracks":[{"id":"7fc79eae-ecee-49bf-a5fa-36507c85d241","name":"A","language":"und","locked":false,"visible":true,"layout":{"anchor":3,"x":0.12345678912345678},"style":{"font":"Inter"},"cues":[]}]}"""u8);
        string text = System.Text.Encoding.UTF8.GetString(doc.Insert(0, 1, 3, "Title").Configure(0, true, false, 4).Encode());
        Assert.Contains("0.12345678912345678", text);
        Assert.Contains("Inter", text);
    }

    /// <summary>Reject malformed cues before storing them.</summary>
    [Fact]
    public void RejectInvalidInputs()
    {
        Assert.Throws<InvalidDataException>(() => Captions.Decode("null"u8));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack(" "));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => Empty.AddTrack("A", "en", -1));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A\0"));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", "en-"));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", "abcdefghj"));
        Assert.Throws<ArgumentException>(() => Empty.AddTrack("A", "en_UK"));
        var doc = Empty.AddTrack("A");
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 0, 1, "a\0b"));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 0, (long)int.MaxValue + 1, "text"));
        Assert.Equal(int.MaxValue, doc.Insert(0, 0, int.MaxValue, "t").Tracks[0].Cues.Single().End);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Configure(0, true, true, 9));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, -1, 4, "X"));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 1, 1, "X"));
        Assert.Throws<ArgumentException>(() => doc.Insert(0, 0, 1, " "));
    }
}
