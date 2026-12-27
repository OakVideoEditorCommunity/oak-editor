using Xunit;
using Oak.Application;
using Quercus;

namespace Oak.UnitTests;

public sealed class SidechainTests
{

    /// <summary>Filter invalid sidechain sources and display lane names.</summary>
    [Fact]
    public void AvailableTracksExcludeInvalidSourcesAndFormatLabels()
    {
        var tracks = new[]
        {
            Track(1, TrackMedia.Audio, 0),
            Track(2, TrackMedia.Audio, 1),
            Track(3, TrackMedia.Audio, 2),
            Track(6, TrackMedia.Audio, 3),
            Track(4, TrackMedia.Video, 0),
            Track(5, TrackMedia.Subtitle, 0),
            Track(0, TrackMedia.Audio, 4),
            Track(2, TrackMedia.Audio, 1)
        };
        // Read the user-facing option label.
        string Label(ulong id) => id switch
        {
            2 => "  Dialogue  ",
            3 => "A3",
            _ => ""
        };

        var options = SidechainRouting.AvailableTracks(tracks, 1, Label);

        Equal(3, options.Length);
        Equal(new SidechainTrackOption(2, "A2 · Dialogue"), options[0]);
        Equal(new SidechainTrackOption(3, "A3"), options[1]);
        Equal(new SidechainTrackOption(6, "A4"), options[2]);
    }

    /// <summary>Prevent self-routing and cross-sequence references.</summary>
    [Fact]
    public void RouteValidationAcceptsOnlyOtherAudioTracksInTheSequence()
    {
        var tracks = new[]
        {
            Track(1, TrackMedia.Audio, 0),
            Track(2, TrackMedia.Audio, 1),
            Track(3, TrackMedia.Video, 0)
        };

        SidechainRouting.ValidateTrack(tracks, 1, null);
        SidechainRouting.ValidateTrack(tracks, 1, 2);
        foreach (ulong invalid in new ulong[] { 0, 1, 3, 999 })
            Throws<ArgumentException>(() => SidechainRouting.ValidateTrack(tracks, 1, invalid));
    }

    /// <summary>Represent clearing and missing routes without losing selection.</summary>
    [Fact]
    public void PickerOptionsRoundTripClearAndPreserveStaleRoutes()
    {
        var tracks = new[]
        {
            new SidechainTrackOption(201, "A2 · Dialogue"),
            new SidechainTrackOption(202, "A3"),
            new SidechainTrackOption(201, "duplicate"),
            new SidechainTrackOption(0, "invalid"),
            new SidechainTrackOption(1, "self")
        };

        var selected = SidechainOptions.Create(tracks, 1, 201, "自动（传统混音）", "不可用音轨");
        Equal(3, selected.Length);
        Equal(new SidechainChoice(null, "自动（传统混音）", true), selected[0]);
        Equal(new SidechainChoice(201, "A2 · Dialogue", true), selected[1]);
        Equal(new SidechainChoice(202, "A3", true), selected[2]);

        var cleared = SidechainOptions.Create(tracks, 1, null, "Auto (Legacy Mix)", "Unavailable track");
        Equal(new SidechainChoice(null, "Auto (Legacy Mix)", true), cleared[0]);
        var zero = SidechainOptions.Create(tracks, 1, 0, "Auto (Legacy Mix)", "Unavailable track");
        Equal(3, zero.Length);

        var stale = SidechainOptions.Create(tracks, 1, 999, "Auto (Legacy Mix)", "Unavailable track");
        Equal(4, stale.Length);
        Equal(new SidechainChoice(999, "Unavailable track (#999)", false), stale[^1]);

        var staleChinese = SidechainOptions.Create(tracks, 1, 1, "自动（传统混音）", "不可用音轨");
        Equal(new SidechainChoice(1, "不可用音轨 (#1)", false), staleChinese[^1]);
    }

    /// <summary>Build a candidate source lane.</summary>
    private static TimelineTrack Track(ulong id, TrackMedia media, int index) =>
        new(id, media, index, Array.Empty<TimelineBlock>(), false, false, false);

    /// <summary>Compare the selected and expected route.</summary>
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }

    /// <summary>Require invalid routing to fail.</summary>
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        catch (Exception error)
        {
            throw new InvalidOperationException($"Expected {typeof(T).Name}, got {error.GetType().Name}", error);
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
