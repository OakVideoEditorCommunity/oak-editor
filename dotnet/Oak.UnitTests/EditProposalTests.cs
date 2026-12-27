using Oak.Application;
using Quercus;
using System.Text.Json.Nodes;
using Xunit;

public class EditProposalTests
{
    /// <summary>Snap proposed markers to sequence timing.</summary>
    [Theory]
    [InlineData("""{"time":0}""", 0, "Marker")]
    [InlineData("""{"time":{"num":1,"den":2},"name":"复核"}""", 15, "复核")]
    [InlineData("""{"time":30}""", 30, "Marker")]
    public void MarkerUsesSequenceGrid(string json, long frame, string label)
    {
        var plan = Resolve(json, EditProposal.Mark);
        Assert.Equal(frame, plan.Frame);
        Assert.Equal(label, plan.MarkerName);
    }

    /// <summary>Do not reinterpret a broken marker as another action.</summary>
    [Theory]
    [InlineData("""{"time":31}""")]
    [InlineData("""{"time":0,"color":"#abcdef"}""")]
    [InlineData("""{"time":0,"name":null}""")]
    [InlineData("""{"time":0,"name":"  "}""")]
    [InlineData("""{"time":0,"name":"x\ny"}""")]
    [InlineData("""{"time":0,"name":"x\u202ey"}""")]
    [InlineData("""{"time":0,"sequence":"other"}""")]
    public void InvalidMarkerCannotBecomeTrackEdit(string json) =>
        Assert.Throws<InvalidDataException>(() => Resolve(json, EditProposal.Mark));

    private static readonly Sequence Sequence = new(9, "seq", 640, 360, new(30000, 1001));
    private static readonly TimelineTrack Track = new(4, TrackMedia.Video, 0,
        [new(42, "x", new(0, 1), new(1001, 1000), true)], false, false, false);

    /// <summary>Resolve the proposed operation against the fixture.</summary>
    private static EditProposal Resolve(string json, string tool = EditProposal.Split) =>
        EditProposal.Resolve(Sequence, [Track], tool, JsonNode.Parse(json)!.AsObject());

    /// <summary>Round split positions at sequence precision.</summary>
    [Theory]
    [InlineData("""{"clip":"42","time":15}""")]
    [InlineData("""{"clip":"42","time":{"num":1,"den":2}}""")]
    public void SplitRoundsOnTheSequenceGrid(string json)
    {
        var cut = Resolve(json);
        Assert.Equal(15, cut.Frame);
        Assert.Equal(42UL, cut.Clip);
        Assert.Equal(4UL, cut.Track);
    }

    /// <summary>Require a cut within the identified clip.</summary>
    [Theory]
    [InlineData("""{"clip":"42","time":0}""")]
    [InlineData("""{"clip":"42","time":30}""")]
    [InlineData("""{"clip":"42","time":-1}""")]
    [InlineData("""{"clip":"42","time":{"num":1,"den":0}}""")]
    [InlineData("""{"clip":"42","time":{"num":-1,"den":1}}""")]
    [InlineData("""{"clip":"42","time":{"num":1}}""")]
    [InlineData("""{"clip":"42","time":12,"extra":1}""")]
    [InlineData("""{"clip":null,"time":12}""")]
    [InlineData("""{"clip":"42","time":{"num":null,"den":1}}""")]
    [InlineData("""{"clip":"42","time":{"num":1,"den":null}}""")]
    [InlineData("""{"clip":"42","time":null}""")]
    [InlineData("""{"clip":"43","time":12}""")]
    public void CannotCutOutsideTheNamedClip(string json) =>
        Assert.Throws<InvalidDataException>(() => Resolve(json));

    /// <summary>Reject ambiguous destinations and unsupported targets.</summary>
    [Fact]
    public void RejectsLockedAmbiguousAndCaptionTargets()
    {
        var args = JsonNode.Parse("""{"clip":"42","time":12}""")!.AsObject();
        foreach (var track in new[] { Track with { Locked = true }, Track with { Media = TrackMedia.Subtitle },
            Track with { Blocks = [Track.Blocks[0], Track.Blocks[0] with { Id = 43 }] } })
            Assert.Throws<InvalidDataException>(() => EditProposal.Resolve(Sequence, [track], EditProposal.Split, args));
    }

    /// <summary>Limit append operations to the active sequence tail.</summary>
    [Fact]
    public void AppendsOnlyAtTheEndOfTheActiveSequence()
    {
        var audio = Resolve("""{"type":"audio"}""", EditProposal.Add);
        Assert.Equal(TrackMedia.Audio, audio.Media);
        Assert.Equal(0, audio.Index);
        var video = Resolve("""{"type":"video","index":1,"sequence":"9"}""", EditProposal.Add);
        Assert.Equal(1, video.Index);
        Assert.Null(video.Track);
    }

    /// <summary>Avoid substituting unrelated targets for missing ones.</summary>
    [Theory]
    [InlineData("""{"type":"video","sequence":null}""")]
    [InlineData("""{"type":"video","index":null}""")]
    [InlineData("""{"type":null}""")]
    [InlineData("""{"type":"subtitle"}""")]
    [InlineData("""{"type":"video","index":0}""")]
    [InlineData("""{"type":"audio","sequence":"10"}""")]
    [InlineData("""{"type":"audio","other":1}""")]
    public void NoImplicitFallback(string json) =>
        Assert.Throws<InvalidDataException>(() => Resolve(json, EditProposal.Add));
}
