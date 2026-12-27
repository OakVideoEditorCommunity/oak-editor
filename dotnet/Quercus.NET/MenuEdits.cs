namespace Quercus;

public sealed unsafe partial class EditorSession
{
    private QuercusClipboardClip[] clipboard = [];

    /// <summary>Select the sequence before issuing active-timeline commands.</summary>
    private void ActivateSequence(ulong sequence)
    {
        if (CurrentSequence != sequence) SelectSequence(sequence);
    }

    internal static ulong[] IntegralSelection(IReadOnlyList<TimelineTrack> tracks, Rational rate, IEnumerable<ulong> selected)
    {
        var ids = selected.ToHashSet();
        return new ClipMove(0, rate, ClipMove.Spans(tracks, rate, ids), ids, tracks: tracks)
            .Moving.Select(span => span.Id).ToArray();
    }

    private ulong[] IntegralSelection(ulong sequence, IEnumerable<ulong> selection, bool followLinks)
    {
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var tracks = Tracks(sequence);
        var ids = ResolveSelection(tracks, selection, followLinks ? LinkedBlocks : _ => []);
        return IntegralSelection(tracks, rate, ids);
    }

    /// <summary>Capture selected clips for later pasting.</summary>
    public void CopyTimeline(ulong sequence, ulong[] selection, bool followLinks = true)
    {
        ActivateSequence(sequence);
        // Wire clipboard timestamps use frames. Reject non-integral bounds
        // before Cut can remove the originals or a paste can shorten them.
        var ids = IntegralSelection(sequence, selection, followLinks);
        var copy = new QuercusClipboardClip[ids.Length];
        clipboard = [];
        fixed (ulong* blocks = ids)
        fixed (QuercusClipboardClip* output = copy)
        {
            var result = RunEdit(EditOperation.CopyClips, new() {
                ids = (nint)blocks, ids_len = (nuint)ids.Length,
                result_clipboard = (nint)output, result_clipboard_capacity = (nuint)copy.Length
            }, "");
            if (result.clipboard_len != (nuint)copy.Length)
                throw new InvalidOperationException("Selection includes unsupported clipboard sources");
        }
        clipboard = copy;
    }

    /// <summary>Place clipboard content with the requested insert or overwrite semantics.</summary>
    public void PasteTimeline(ulong sequence, long frame, bool insert, ulong? targetTrack = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        if (clipboard.Length == 0) throw new InvalidOperationException("Empty clip clipboard");
        ActivateSequence(sequence);
        ulong destination = ValidatePaste(Tracks(sequence), clipboard, frame, targetTrack);
        var output = new ulong[clipboard.Length];
        fixed (ulong* ids = output)
            RunEdit(insert ? EditOperation.PasteClipsInsert : EditOperation.PasteClips, new() {
                a = destination, in_ts = frame, result_ids = (nint)ids, result_ids_capacity = (nuint)output.Length
            }, "");
    }

    /// <summary>Verify the destination against clipboard requirements.</summary>
    internal static ulong ValidatePaste(IReadOnlyList<TimelineTrack> tracks, QuercusClipboardClip[] clipboard,
        long frame, ulong? targetTrack)
    {
        var target = targetTrack is ulong id
            ? tracks.SingleOrDefault(track => track.Id == id) ?? throw new InvalidOperationException("Missing destination track")
            : null;
        if (target?.Media == TrackMedia.Subtitle) target = null;
        if (target is { Locked: true })
            throw new InvalidOperationException("Missing or locked destination");
        foreach (var group in clipboard.GroupBy(c => c.kind))
        {
            var rows = tracks.Where(t => (int)t.Media == group.Key).OrderBy(t => t.Index).ToArray();
            if (rows.Length == 0) throw new InvalidOperationException("Missing or locked destination");
            int targetPos = -1, minIndex = 0;
            if (target != null && (int)target.Media == group.Key)
            {
                targetPos = Array.FindIndex(rows, t => t.Id == target.Id);
                minIndex = group.Min(c => checked((int)c.track_index));
            }
            foreach (var clip in group)
            {
                _ = checked(frame + (clip.start_ts - clipboard[0].start_ts) + clip.length_ts);
                int destIndex = targetPos >= 0
                    ? checked(targetPos + ((int)clip.track_index - minIndex))
                    : Math.Min((int)clip.track_index, rows.Length - 1);
                if (destIndex < 0 || destIndex >= rows.Length || rows[destIndex].Locked)
                    throw new InvalidOperationException("Missing or locked destination");
            }
        }
        return target?.Id ?? 0;
    }

    /// <summary>The command consumes one half of the transition. Round to
    /// whole sequence frames, with at least one frame on each side.</summary>
    public static Rational TransitionHalf(Rational fps, decimal seconds)
    {
        if (fps.Numerator <= 0 || fps.Denominator <= 0) throw new ArgumentException(nameof(fps));
        if (seconds is < 0 or > 60) throw new ArgumentOutOfRangeException(nameof(seconds));
        decimal count = decimal.Round(seconds * fps.Numerator / (2m * fps.Denominator), MidpointRounding.AwayFromZero);
        return new(checked((long)Math.Max(1m, count) * fps.Denominator), fps.Numerator);
    }

    /// <summary>Supply the default transition duration to a clip operation.</summary>
    public void ClipCommand(ulong sequence, ulong[] selection, EditOperation op, string name = "", double speed = 1) =>
        ClipCommand(sequence, selection, op, name, speed, 0.5m);

    /// <summary>Dispatch clip operations with an explicit duration in seconds.</summary>
    public void ClipCommand(ulong sequence, ulong[] selection, EditOperation op, string name, double speed, decimal transitionSeconds)
    {
        ActivateSequence(sequence);
        var ids = LinkedSelection(sequence, selection);
        if (op == EditOperation.RenameBlocks) ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (op == EditOperation.SetClipsSpeed && (!double.IsFinite(speed) || speed <= 0))
            throw new ArgumentOutOfRangeException(nameof(speed));
        if (op is not (EditOperation.RenameBlocks or EditOperation.SetClipsSpeed or EditOperation.NestClips
            or EditOperation.DuplicateClips or EditOperation.AddDefaultTransition))
            throw new ArgumentException(nameof(op));
        if (op is EditOperation.DuplicateClips or EditOperation.NestClips)
            _ = IntegralSelection(sequence, ids, followLinks: false);
        var output = new ulong[ids.Length];
        fixed (ulong* input = ids, result = output)
            RunEdit(op, new() {
                ids = (nint)input, ids_len = (nuint)ids.Length, speed = speed, rate = op == EditOperation.AddDefaultTransition
                    ? TransitionHalf(Native.sequence_frame_rate(project, sequence), transitionSeconds) : new(1, 2),
                result_ids = (nint)result, result_ids_capacity = (nuint)output.Length
            }, name);
    }

    /// <summary>Remove the requested timeline track.</summary>
    public void RemoveTrack(ulong sequence, ulong id)
    {
        var track = Tracks(sequence).Single(t => t.Id == id);
        if (track.Locked) throw new InvalidOperationException("Track locked");
        if (track.Media == TrackMedia.Subtitle)
        {
            var before = ReadCaptions(sequence);
            ReplaceCaptions(sequence, before, before.RemoveTrack(track.Index));
            return;
        }
        BeginEditGroup("Remove track");
        try
        {
            foreach (var block in track.Blocks.Where(b => !b.IsClip))
                EditTransition(sequence, block.Id, null);
            foreach (var block in track.Blocks.Reverse().Where(b => b.IsClip))
                RunEdit(EditOperation.DeleteClip, new() { a = block.Id }, "");
            RunEdit(EditOperation.RemoveTrack, new() { a = id }, "");
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }

    /// <summary>Require an empty track before removal.</summary>
    public void RemoveEmptyTrack(ulong sequence, ulong id)
    {
        var track = Tracks(sequence).Single(t => t.Id == id);
        if (track.Locked || track.Blocks.Count > 0 || track.Media == TrackMedia.Subtitle)
            throw new InvalidOperationException("Choose an empty unlocked audio or video track");
        RunEdit(EditOperation.RemoveTrack, new() { a = id }, "");
    }

    /// <summary>Delete the specified frame range with optional ripple behavior.</summary>
    public void DeleteRange(ulong sequence, long start, long end, bool ripple)
    {
        if (start < 0 || end <= start) throw new ArgumentOutOfRangeException(nameof(start));
        ActivateSequence(sequence);
        RunEdit(EditOperation.DeleteArea, new() { in_ts = start, out_ts = end, ripple = ripple ? (byte)1 : (byte)0 }, "");
    }

    /// <summary>Enumerate marker times and labels for one sequence.</summary>
    public IReadOnlyList<(Rational Time, string Label)> Markers(ulong sequence)
    {
        ActivateSequence(sequence);
        var names = MarkerNames();
        var result = new (Rational, string)[names.Count];
        for (int i = 0; i < names.Count; i++)
        {
            EditorMarkerRaw marker;
            if (Native.editor_marker_at(session, i, &marker) == 0)
                throw new InvalidDataException("Marker changed");
            result[i] = (marker.time.in_, names[i]);
        }
        return result;
    }

    /// <summary>Apply a marker edit at the exact rational position.</summary>
    public void Marker(ulong sequence, Rational time, string? label)
    {
        ActivateSequence(sequence);
        if (label != null) AddMarker(time, label);
        else RunEdit(EditOperation.MarkerRemove, new() { rate = time }, "");
    }

    /// <summary>Read the optional marked interval for playback and export.</summary>
    public (Rational Start, Rational End)? WorkArea(ulong sequence)
    {
        ActivateSequence(sequence);
        TimeRange range;
        return Native.editor_workarea(session, &range) == 0 ? null : (range.in_, range.@out);
    }

    /// <summary>Write both work-area boundaries and their enabled state.</summary>
    public void WorkArea(ulong sequence, Rational start, Rational end, bool enabled)
    {
        ActivateSequence(sequence);
        TimeRange previous = new() { in_ = new(0, 1), @out = new(0, 1) };
        Native.editor_workarea(session, &previous);
        RunEdit(EditOperation.WorkareaSetUndoable, new() {
            enabled = enabled ? (byte)1 : (byte)0, old_range = previous,
            range = new() { in_ = start, @out = end }
        }, "");
    }
}
