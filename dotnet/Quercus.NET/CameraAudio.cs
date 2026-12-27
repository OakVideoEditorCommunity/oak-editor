namespace Quercus;

public sealed unsafe partial class EditorSession
{
    // A camera clip is the whole source sequence. Its linked sound is a
    // recording with a possibly negative in-point, not a mix of all angles.
    /// <summary>Identify the recording underlying a camera angle.</summary>
    private ulong? CameraRecording(ulong clip, bool initial)
    {
        RawMulticamState state;
        if (Native.editor_multicam_state(session, clip, &state) == 0) return null;
        var tracks = Tracks(state.sequence);
        int angle = state.current_source;
        if (initial)
        {
            var first = tracks.Where(t => t.Media == TrackMedia.Video && !t.Muted)
                .OrderBy(t => t.Index).FirstOrDefault(t => t.Blocks.Any(b =>
                    b.IsClip && b.Enabled && b.Start.Numerator == 0));
            if (first != null && first.Index != angle)
            {
                angle = first.Index;
                RunEdit(EditOperation.SwitchMulticam, new() { a = clip, kind = angle, rate = new(0, 1) }, "");
            }
        }
        return tracks.FirstOrDefault(t => t.Media == TrackMedia.Audio && t.Index == angle)?
            .Blocks.FirstOrDefault(b => b.IsClip && b.Audio != null)?.FootageId;
    }

    /// <summary>Locate missing audio counterparts for the selected multicam hosts.</summary>
    private IEnumerable<ulong> MissingCameraAudio(ulong host, ulong[] clips)
    {
        var selected = clips.ToHashSet();
        return Tracks(host).Where(t => t.Media == TrackMedia.Video && !t.Locked)
            .SelectMany(t => t.Blocks).Where(b => b.IsClip && selected.Contains(b.Id) &&
                LinkedBlocks(b.Id).Count == 0 && CameraRecording(b.Id, false) != null).Select(b => b.Id);
    }

    /// <summary>Check whether the selection contains restorable camera audio.</summary>
    public bool CanRestoreCameraAudio(ulong host, ulong[] clips) => clips.Length != 0 && MissingCameraAudio(host, clips).Any();

    /// <summary>Restore missing camera audio in the host sequence.</summary>
    public void RestoreCameraAudio(ulong host, ulong[] clips)
    {
        ActivateSequence(host);
        var missing = MissingCameraAudio(host, clips).ToArray();
        if (missing.Length == 0) throw new InvalidOperationException("No missing camera audio");
        BeginEditGroup("Restore multicam audio");
        try
        {
            foreach (var id in missing) AttachCameraAudio(host, id, false);
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }

    // Never overwrite an unrelated recording when repairing an existing edit.
    /// <summary>Link the replacement audio to the corresponding video host.</summary>
    private void AttachCameraAudio(ulong host, ulong clip, bool initial)
    {
        if (CameraRecording(clip, initial) is not { } recording) return;
        var tracks = Tracks(host);
        var rate = VideoSequences().Single(s => s.Id == host).FrameRate;
        var spans = ClipMove.Spans(tracks, rate, new HashSet<ulong> { clip });
        var video = spans.Single(b => b.Id == clip);
        var index = tracks.Single(t => t.Id == video.Track).Index;
        var lane = tracks.Where(t => t.Media == TrackMedia.Audio && !t.Locked)
            .OrderByDescending(t => t.Index == index).FirstOrDefault(t =>
                !spans.Any(b => b.Track == t.Id && b.IsClip && b.Start < video.End && video.Start < b.End));
        if (lane == null)
        {
            var id = AddTrack(TrackMedia.Audio);
            lane = Tracks(host).Single(t => t.Id == id);
        }
        var audio = PlaceAudio(recording, (nuint)lane.Index, video.Start, video.End);
        EditClips(host, [clip, audio], ClipAction.ToggleLinks);
        RunEdit(EditOperation.AlignMulticamAudio, new() { a = clip }, "");
    }
}
