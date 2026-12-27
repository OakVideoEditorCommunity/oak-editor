using System.Text;
using System.Text.Json.Nodes;
using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class OverwriteCaptionsTests
{
    private static Captions Start => Captions.Decode("""{"tracks":[]}"""u8).AddTrack("A").AddTrack("B");
    /// <summary>Create the raw cue representation for overwrite checks.</summary>
    private static JsonNode Raw(Captions doc) => JsonNode.Parse(doc.Encode())!["tracks"]![0]!["cues"]!;

    /// <summary>Vacate the original range before replacing overlapping material.</summary>
    [Fact]
    public void MoveWithinTrackExcludesSourceBeforeClearingDestination()
    {
        var before = Start.Insert(0, 1, 5, "a").Insert(0, 5, 10, "b").Insert(0, 10, 15, "c");
        var (a, b, c) = (before.Tracks[0].Cues[0], before.Tracks[0].Cues[1], before.Tracks[0].Cues[2]);
        var moved = before.OverwriteCue(b.Id, 0, 3, 13);
        Assert.Equal(new CaptionCue[] { a with { End = 3 }, b with { Start = 3, End = 13 }, c with { Start = 13 } },
            moved.Tracks[0].Cues.ToArray());
        Assert.Equal(new CaptionCue[] { a, b, c }, before.Tracks[0].Cues.ToArray());
        var narrowed = before.OverwriteCue(b.Id, 0, 6, 7);
        Assert.Equal(new CaptionCue[] { a, b with { Start = 6, End = 7 }, c }, narrowed.Tracks[0].Cues.ToArray());
    }

    /// <summary>Preserve style without duplicating a split cue ID.</summary>
    [Fact]
    public void SplitCopiesStyleAndKeepsOnlyOneOriginalIdentity()
    {
        var before = Start.Insert(0, 2, 14, "原文");
        var id = before.Tracks[0].Cues.Single().Id;
        var style = new CaptionStyle { Font = "Inter", Weight = 600 };
        var after = before.SetStyle(0, id, style).OverwriteInsert(0, 4, 7, "覆盖");
        var cues = after.Tracks[0].Cues;
        Assert.Equal(3, cues.Select(c => c.Id).Distinct().Count());
        Assert.Equal(new CaptionCue(id, 2, 4, "原文"), cues[0]);
        Assert.Equal("覆盖", cues[1].Text);
        Assert.Equal(new CaptionCue(cues[2].Id, 7, 14, "原文"), cues[2]);
        Assert.Equal(style, after.Style(0, id));
        Assert.Equal(style, after.Style(0, cues[2].Id));
        Assert.Equal(before.Style(0), after.Style(0, cues[1].Id));
    }

    /// <summary>Keep moved styles when replacing destination cues.</summary>
    [Fact]
    public void MoveBetweenTracksReplacesWholeCuesAndPreservesStyle()
    {
        var before = Start.Insert(0, 3, 5, "a").Insert(1, 0, 3, "b").Insert(1, 3, 7, "c")
            .Insert(1, 8, 11, "d").Insert(1, 11, 18, "e");
        var style = new CaptionStyle { Font = "Inter" };
        var source = before.Tracks[0].Cues.Single();
        var previous = before.Tracks[1].Cues;
        var moved = before.SetStyle(0, null, style).OverwriteCue(source.Id, 1, 3, 11);
        Assert.Empty(moved.Tracks[0].Cues);
        Assert.Equal(new CaptionCue[] { previous[0], source with { End = 11 }, previous[3] }, moved.Tracks[1].Cues.ToArray());
        Assert.Equal(style, moved.Style(1, source.Id));
        Assert.NotEqual(style, moved.Style(1));
    }

    /// <summary>Retain relative word positions and word count through retiming.</summary>
    [Fact]
    public void RelativeWordTimingCanBeMovedAndRetimeNeverDropsAWord()
    {
        var json = JsonNode.Parse(Start.Insert(0, 0, 10, "one two").Encode())!;
        var cue = json["tracks"]![0]!["cues"]![0]!;
        cue["words"] = JsonNode.Parse("""[{"start":0,"end":1},{"start":1,"end":10}]""");
        cue["actor"] = "Alice";
        var before = Captions.Decode(Encoding.UTF8.GetBytes(json.ToJsonString()));
        var id = before.Tracks[0].Cues[0].Id;
        var moved = Raw(before.OverwriteCue(id, 0, 10, 20));
        Assert.True(JsonNode.DeepEquals(cue["words"], moved[0]!["words"]));
        var split = Raw(before.OverwriteInsert(0, 2, 8, "new"));
        foreach (int i in new[] { 0, 2 })
        {
            Assert.Equal("Alice", (string?)split[i]!["actor"]);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"start":0,"end":1},{"start":1,"end":2}]"""),
                split[i]!["words"]));
        }
        Assert.Throws<InvalidOperationException>(() => before.OverwriteInsert(0, 1, 8, "too short"));
    }

    /// <summary>Validate the complete operation before any mutation.</summary>
    [Fact]
    public void LocksAndValidationApplyBeforeCommittingAndInsertRemainsStrict()
    {
        var before = Start.Insert(0, 1, 3, "a").Configure(1, true, true, 7);
        var id = before.Tracks[0].Cues.Single().Id;
        Assert.Throws<InvalidOperationException>(() => before.OverwriteCue(id, 1, 0, 2));
        Assert.Throws<InvalidOperationException>(() => before.Configure(0, true, true, 7).OverwriteCue(id, 0, 0, 2));
        Assert.Throws<InvalidOperationException>(() => before.OverwriteInsert(1, 0, 3, "x"));
        Assert.Throws<InvalidOperationException>(() => before.Insert(0, 1, 2, "x"));
        Assert.Throws<ArgumentException>(() => before.OverwriteCue(Guid.Empty, 0, 1, 2));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, -1, 2, "x"));
        Assert.Throws<ArgumentException>(() => before.OverwriteCue(id, 0, 2, 2));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, 1, long.MaxValue, "x"));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, 0, 1, " "));
        Assert.Throws<ArgumentException>(() => before.OverwriteInsert(0, 0, 1, "x\0"));
        Assert.Equal(new CaptionCue(id, 1, 3, "a"), before.Tracks[0].Cues.Single());
    }

    /// <summary>Deep-copy pasted metadata and allocate a new cue identity.</summary>
    [Fact]
    public void PasteCueClonesJsonUsesFreshIdKeepsDurationAndOverwritesRange()
    {
        var json = JsonNode.Parse(Start.Insert(0, 10, 16, "one two").Encode())!;
        var sourceCue = json["tracks"]![0]!["cues"]![0]!;
        sourceCue["words"] = JsonNode.Parse("""[{"start":0,"end":2},{"start":2,"end":6}]""");
        sourceCue["actor"] = "Alice";
        sourceCue["spans"] = JsonNode.Parse("""[{"start":0,"end":3,"bold":true}]""");
        var source = Captions.Decode(Encoding.UTF8.GetBytes(json.ToJsonString()));
        var sourceId = source.Tracks[0].Cues.Single().Id;
        var style = new CaptionStyle { Font = "Inter", Weight = 600 };
        source = source.SetStyle(0, sourceId, style);
        var before = Start.Insert(1, 0, 4, "left").Insert(1, 4, 8, "covered").Insert(1, 8, 12, "right");
        var after = before.PasteCue(source, sourceId, 1, 5);
        var cues = after.Tracks[1].Cues;
        Assert.Equal(4, cues.Count);
        Assert.Equal(before.Tracks[1].Cues[0], cues[0]);
        Assert.Equal(new CaptionCue(cues[1].Id, 4, 5, "covered"), cues[1]);
        Assert.Equal(5, cues[2].Start);
        Assert.Equal(11, cues[2].End);
        Assert.Equal("one two", cues[2].Text);
        Assert.Equal(new CaptionCue(cues[3].Id, 11, 12, "right"), cues[3]);
        Assert.NotEqual(sourceId, cues[2].Id);
        Assert.Equal(4, cues.Select(c => c.Id).Distinct().Count());
        Assert.Equal(style, after.Style(1, cues[2].Id));
        var pasted = JsonNode.Parse(after.Encode())!["tracks"]![1]!["cues"]![2]!;
        Assert.True(JsonNode.DeepEquals(sourceCue["words"], pasted["words"]));
        Assert.True(JsonNode.DeepEquals(sourceCue["spans"], pasted["spans"]));
        Assert.Equal("Alice", (string?)pasted["actor"]);
        Assert.Equal(new CaptionCue(sourceId, 10, 16, "one two"), source.Tracks[0].Cues.Single());
        Assert.Equal(3, before.Tracks[1].Cues.Count);
    }

    /// <summary>Retain effective style across different track defaults.</summary>
    [Fact]
    public void PasteCuePreservesEffectiveInheritedStyleAcrossTracks()
    {
        var style = new CaptionStyle { Font = "Inter", Weight = 600 };
        var destinationStyle = new CaptionStyle { Font = "Serif" };
        var source = Start.Insert(0, 2, 10, "source").SetStyle(0, null, style);
        var sourceId = source.Tracks[0].Cues.Single().Id;
        var before = Start.Insert(1, 0, 4, "covered").SetStyle(1, null, destinationStyle);
        var after = before.PasteCue(source, sourceId, 1, 4);
        var pasted = after.Tracks[1].Cues[1];
        Assert.Equal(new CaptionCue(pasted.Id, 4, 12, "source"), pasted);
        Assert.NotEqual(sourceId, pasted.Id);
        Assert.Equal(style, after.Style(1, pasted.Id));
        Assert.Equal(destinationStyle, after.Style(1));
        var raw = JsonNode.Parse(after.Encode())!["tracks"]![1]!["cues"]![1]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(source.Encode())!["tracks"]![0]!["style"], raw["style"]));
        Assert.Null(JsonNode.Parse(source.Encode())!["tracks"]![0]!["cues"]![0]!["style"]);
    }

    /// <summary>Keep word timing independent of the source snapshot.</summary>
    [Fact]
    public void PasteCueFromSameSnapshotKeepsRelativeWordsAndSourceUnchanged()
    {
        var json = JsonNode.Parse(Start.Insert(0, 3, 9, "ab cd").Encode())!;
        var cue = json["tracks"]![0]!["cues"]![0]!;
        cue["words"] = JsonNode.Parse("""[{"start":0,"end":3},{"start":3,"end":6}]""");
        var before = Captions.Decode(Encoding.UTF8.GetBytes(json.ToJsonString()));
        var id = before.Tracks[0].Cues.Single().Id;
        var after = before.PasteCue(before, id, 1, 10);
        var pasted = after.Tracks[1].Cues.Single();
        Assert.Equal(new CaptionCue(pasted.Id, 10, 16, "ab cd"), pasted);
        Assert.NotEqual(id, pasted.Id);
        Assert.Equal(before.Tracks[0].Cues.Single(), after.Tracks[0].Cues.Single());
        var raw = JsonNode.Parse(after.Encode())!["tracks"]![1]!["cues"]![0]!;
        Assert.True(JsonNode.DeepEquals(cue["words"], raw["words"]));
    }

    /// <summary>Protect clipboard state from failed edits.</summary>
    [Fact]
    public void PasteCueValidatesArgumentsAndKeepsSnapshotsImmutable()
    {
        var source = Start.Insert(0, 2, 5, "a").Configure(0, true, true, 7);
        var id = source.Tracks[0].Cues.Single().Id;
        var destination = Start.Insert(1, 1, 3, "b").Configure(1, true, true, 7);
        var empty = Start;
        Assert.Throws<ArgumentNullException>(() => destination.PasteCue(null!, id, 1, 0));
        Assert.Throws<ArgumentException>(() => destination.PasteCue(source, Guid.Empty, 1, 0));
        Assert.Throws<InvalidOperationException>(() => destination.PasteCue(source, id, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => empty.PasteCue(source, id, 2, 0));
        Assert.Throws<ArgumentException>(() => empty.PasteCue(source, id, 0, -1));
        Assert.Throws<ArgumentException>(() => empty.PasteCue(source, id, 0, int.MaxValue - 1));
        Assert.Empty(empty.Tracks[0].Cues);
        Assert.Equal(new CaptionCue(id, 2, 5, "a"), source.Tracks[0].Cues.Single());
        var copied = empty.PasteCue(source, id, 0, 0);
        Assert.Equal(new CaptionCue(copied.Tracks[0].Cues.Single().Id, 0, 3, "a"),
            copied.Tracks[0].Cues.Single());
        Assert.NotEqual(id, copied.Tracks[0].Cues.Single().Id);
    }
}
