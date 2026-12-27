using System.Text;
using System.Text.Json.Nodes;
using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class CaptionClipboardSyncTests
{
    private static Captions Empty => Captions.Decode("""{"tracks":[]}"""u8);

    /// <summary>Convert cue endpoints and relative word timing together.</summary>
    [Fact]
    public void CrossRatePasteMapsBothCueBoundariesAndRetimesWords()
    {
        var json = JsonNode.Parse(Empty.AddTrack("Source").Insert(0, 1, 5, "one two").Encode())!;
        json["tracks"]![0]!["cues"]![0]!["words"] =
            JsonNode.Parse("""[{"start":0,"end":1},{"start":1,"end":4}]""");
        var source = Captions.Decode(Encoding.UTF8.GetBytes(json.ToJsonString()));
        var id = source.Tracks[0].Cues.Single().Id;
        Rational film = new(24, 1), target = new(60, 1);
        long start = Captions.ConvertFrame(1, film, target);
        long end = Captions.ConvertFrame(5, film, target);
        var after = Empty.AddTrack("Target").PasteCues(source, [(id, 0, start, end)]);
        var pasted = after.Tracks[0].Cues.Single();
        Assert.Equal((3L, 13L), (start, end));
        Assert.Equal((3L, 13L), (pasted.Start, pasted.End));
        Assert.NotEqual(id, pasted.Id);
        var words = JsonNode.Parse(after.Encode())!["tracks"]![0]!["cues"]![0]!["words"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"start":0,"end":3},{"start":3,"end":10}]"""), words));
        Assert.Equal(new CaptionCue(id, 1, 5, "one two"), source.Tracks[0].Cues.Single());
        Assert.Equal(24L, Captions.ConvertFrame(30, new(30000, 1001), film));
        Assert.Equal(30L, Captions.ConvertFrame(30, film, film));
    }

    /// <summary>Protect locked and straddling cues during ripple paste.</summary>
    [Fact]
    public void InsertPasteRipplesFollowingCuesWithoutMovingLockedOrSpanningCues()
    {
        var before = Empty.AddTrack("A").AddTrack("Spanning").AddTrack("Locked")
            .Insert(0, 0, 5, "before").Insert(0, 10, 12, "at").Insert(0, 20, 25, "tail")
            .Insert(1, 5, 15, "spanning").Insert(2, 10, 12, "locked")
            .Configure(2, true, true, 7);
        var original = before.Tracks.Select(t => t.Cues.ToArray()).ToArray();
        var after = before.InsertRange(10, 7);
        Assert.Equal([0L, 17L, 27L], after.Tracks[0].Cues.Select(c => c.Start));
        Assert.Equal([5L, 19L, 32L], after.Tracks[0].Cues.Select(c => c.End));
        Assert.Equal(original[1], after.Tracks[1].Cues);
        Assert.Equal(original[2], after.Tracks[2].Cues);
        for (int i = 0; i < original.Length; i++)
            Assert.Equal(original[i], before.Tracks[i].Cues);
        Assert.Same(before, before.InsertRange(30, 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => before.InsertRange(-1, 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => before.InsertRange(10, 0));
    }

    /// <summary>Split intersected cues before closing the editable gap.</summary>
    [Fact]
    public void RangeDeleteSplitsTargetedCuesAndOnlyRipplesEditableTail()
    {
        var before = Empty.AddTrack("A").AddTrack("Inside").AddTrack("Other").AddTrack("Locked")
            .Insert(0, 2, 10, "split").Insert(0, 12, 14, "tail").Insert(1, 4, 7, "inside")
            .Insert(2, 4, 7, "other").Insert(3, 12, 14, "locked").Configure(3, true, true, 7);
        var targets = new HashSet<int> { 0, 1, 3 };
        var lifted = before.DeleteRange(targets, 4, 7, false);
        Assert.Equal([(2L, 4L), (7L, 10L), (12L, 14L)],
            lifted.Tracks[0].Cues.Select(c => (c.Start, c.End)));
        Assert.Empty(lifted.Tracks[1].Cues);
        var extracted = before.DeleteRange(targets, 4, 7, true);
        Assert.Equal([(2L, 4L), (4L, 7L), (9L, 11L)],
            extracted.Tracks[0].Cues.Select(c => (c.Start, c.End)));
        Assert.Empty(extracted.Tracks[1].Cues);
        foreach (var after in new[] { lifted, extracted })
        {
            Assert.Equal(before.Tracks[2].Cues, after.Tracks[2].Cues);
            Assert.Equal(before.Tracks[3].Cues, after.Tracks[3].Cues);
            Assert.Equal(before.Tracks[0].Cues[0].Id, after.Tracks[0].Cues[0].Id);
        }
        Assert.Equal([(2L, 10L), (12L, 14L)], before.Tracks[0].Cues.Select(c => (c.Start, c.End)));
    }

    /// <summary>Validate rates before rescaling clipboard times.</summary>
    [Fact]
    public void CrossRateConversionRejectsInvalidInput()
    {
        Rational rate = new(24, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => Captions.ConvertFrame(-1, rate, rate));
        Assert.Throws<ArgumentOutOfRangeException>(() => Captions.ConvertFrame(0, default, rate));
        Assert.Throws<ArgumentOutOfRangeException>(() => Captions.ConvertFrame(0, rate, default));
    }
}
