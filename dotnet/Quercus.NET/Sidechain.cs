namespace Quercus;

public sealed record SidechainTrackOption(ulong Id, string Label);

public static class SidechainRouting
{
    /// <summary>Enumerate tracks eligible to feed the sidechain.</summary>
    public static SidechainTrackOption[] AvailableTracks(IEnumerable<TimelineTrack> tracks, ulong ownTrack,
        Func<ulong, string> nodeLabel)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(nodeLabel);
        var options = new List<SidechainTrackOption>();
        var seen = new HashSet<ulong>();
        foreach (var track in tracks)
        {
            if (track.Media != TrackMedia.Audio || track.Id == 0 || track.Id == ownTrack || !seen.Add(track.Id)) continue;
            string name = FormattableString.Invariant($"A{track.Index + 1}");
            string custom = nodeLabel(track.Id).Trim();
            options.Add(new(track.Id, custom.Length == 0 || custom == name ? name : $"{name} · {custom}"));
        }
        return options.ToArray();
    }

    /// <summary>Check a proposed source against the processor’s routing context.</summary>
    public static void ValidateTrack(IEnumerable<TimelineTrack> tracks, ulong ownTrack, ulong? track)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (!track.HasValue) return;
        if (track.Value == 0) throw new ArgumentException("Sidechain target is invalid", nameof(track));
        if (track.Value == ownTrack)
            throw new ArgumentException("Sidechain track cannot reference its own track", nameof(track));
        var target = tracks.FirstOrDefault(candidate => candidate.Id == track.Value);
        if (target is null) throw new ArgumentException("Sidechain target is not in this sequence", nameof(track));
        if (target.Media != TrackMedia.Audio)
            throw new ArgumentException("Sidechain target must be an audio track", nameof(track));
    }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Expose available routing choices for the current chain.</summary>
    public IReadOnlyList<SidechainTrackOption> SidechainTracks(AudioChain view)
    {
        CheckAccess();
        if (view.Owner != this) throw new InvalidOperationException("Foreign audio chain");
        return SidechainRouting.AvailableTracks(Tracks(view.Sequence), view.Track, NodeLabel);
    }

    /// <summary>Resolve the optional native sidechain reference for a processor.</summary>
    private ulong? ReadSidechain(ulong clip, int index)
    {
        ulong source;
        if (Native.editor_clip_audio_effect_sidechain_track(session, clip, index, &source) == 0)
            throw new InvalidDataException("Missing sidechain routing");
        return source == 0 ? null : source;
    }

    /// <summary>Use another audio track as the ducking trigger, or null for the legacy mixed-track accumulator.</summary>
    public void SetSidechain(AudioChain view, int index, ulong? track)
    {
        CheckAccess();
        view.Validate(this);
        var effect = view.Effects[index];
        if (effect.Type != AudioEffect.Ducking)
            throw new ArgumentException("Explicit sidechain routing is only supported on Ducking effects", nameof(index));
        if (track.HasValue) SidechainRouting.ValidateTrack(Tracks(view.Sequence), view.Track, track);
        if (effect.SidechainTrack == track) return;
        lock (sessionGate)
            if (Native.editor_set_clip_audio_effect_sidechain_track(session, view.Clip, index, track ?? 0) == 0)
                throw new InvalidOperationException("Cannot set ducking source");
    }
}
