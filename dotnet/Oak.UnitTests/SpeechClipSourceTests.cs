using Oak.Application;
using Quercus;
using Xunit;

public sealed class SpeechClipSourceTests
{
    private static Footage Footage(ulong id, bool audio = true) =>
        new(id, $"clip-{id}.mov", 1920, 1080, new(30, 1), new(120, 1), audio);

    private static TimelineTrack Track(ulong track, TrackMedia media, ulong clip, ulong footage,
        long start = 20, long end = 30, long mediaIn = 5) =>
        new(track, media, 0,
            [new TimelineBlock(clip, $"Clip {clip}", new(start, 1), new(end, 1), true)
            {
                FootageId = footage, MediaIn = new(mediaIn, 1)
            }], false, false, false);

    [Fact]
    public void SelectedAudioClipUsesItsMediaRangeAndTimelineOffset()
    {
        var result = SpeechClipSource.Select(
            [Track(1, TrackMedia.Audio, 10, 100)], 10,
            new Dictionary<ulong, Footage> { [100] = Footage(100) }, _ => []);

        Assert.NotNull(result);
        Assert.Equal(100UL, result.Viewer);
        Assert.Equal(5, result.Start);
        Assert.Equal(10, result.Duration);
        Assert.Equal(15, result.CaptionOffset);
        Assert.Equal("Clip 10", result.Name);
    }

    [Fact]
    public void SilentVideoUsesLinkedAudioClip()
    {
        var result = SpeechClipSource.Select(
            [Track(1, TrackMedia.Video, 20, 200), Track(2, TrackMedia.Audio, 21, 201)], 20,
            new Dictionary<ulong, Footage> { [200] = Footage(200, false), [201] = Footage(201) },
            id => id == 20 ? [21UL] : []);

        Assert.NotNull(result);
        Assert.Equal(201UL, result.Viewer);
        Assert.Equal("Clip 20", result.Name);
    }

    [Fact]
    public void VideoWithAudioDoesNotRequireALinkedClip()
    {
        var result = SpeechClipSource.Select(
            [Track(1, TrackMedia.Video, 30, 300)], 30,
            new Dictionary<ulong, Footage> { [300] = Footage(300) }, _ => []);

        Assert.NotNull(result);
        Assert.Equal(300UL, result.Viewer);
    }

    [Fact]
    public void SilentUnlinkedVideoFallsBackToTheSequence()
    {
        var tracks = new[] { Track(1, TrackMedia.Video, 40, 400) };
        var sources = new Dictionary<ulong, Footage> { [400] = Footage(400, false) };

        Assert.Null(SpeechClipSource.Select(tracks, 40, sources, _ => []));
        Assert.Null(SpeechClipSource.Select(tracks, null, sources, _ => []));
    }
}
