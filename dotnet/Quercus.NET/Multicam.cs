namespace Quercus;

public sealed record Angle(ulong Track, string Name);
public sealed record Multicam(ulong Clip, ulong Node, ulong SourceSequence, int Current,
    int Rows, int Columns, IReadOnlyList<Angle> Angles)
{
    internal ulong? HostSequence { get; init; }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Return the source’s embedded timecode when present.</summary>
    public Rational? SourceTimecode(ulong id)
    {
        CheckAccess();
        Rational value;
        return Native.footage_source_start_time(project, id, &value) != 0 ? value : null;
    }

    /// <summary>Resolve the active camera and available angles at a sequence time.</summary>
    public Multicam? CameraAt(ulong sequence, Rational time)
    {
        CheckAccess();
        if (time.Denominator <= 0 || time.Numerator < 0) throw new ArgumentException("Invalid time");
        ulong clip = Native.editor_multicam_clip_at(session, sequence, time);
        RawMulticamState state;
        if (Native.editor_multicam_state(session, clip, &state) == 0) return null;
        int rows, columns;
        if (state.source_count <= 0 || Native.editor_multicam_grid(state.source_count, &rows, &columns) == 0 ||
            rows <= 0 || columns <= 0 || (long)rows * columns < state.source_count)
            throw new InvalidDataException("Invalid camera grid");
        var angles = new List<Angle>();
        for (int i = 0; i < state.source_count; i++)
        {
            ulong track = Native.editor_multicam_source_track(session, state.multicam, i);
            if (Native.node_id_is_valid(track) == 0) throw new InvalidDataException("Missing camera track");
            int size = Native.editor_multicam_source_name(session, state.multicam, i, null, 0);
            byte[] text = new byte[checked(Math.Max(0, size) + 1)];
            fixed (byte* data = text)
                if (size > 0 && Native.editor_multicam_source_name(session, state.multicam, i, data, (nuint)text.Length) != size)
                    throw new InvalidDataException("Camera label changed");
            angles.Add(new(track, size > 0 ? Utf8.GetString(text, 0, size) : (i + 1).ToString()));
        }
        return new(clip, state.multicam, state.sequence, state.current_source, rows, columns, angles) { HostSequence = sequence };
    }

    /// <summary>Create a synchronized camera host using supplied sources and offsets.</summary>
    public ulong CreateMulticam(Sequence? format, ReadOnlySpan<ulong> footage, string name, double[]? offsets = null)
    {
        CheckAccess();
        if (footage.Length < 2) throw new ArgumentException("Select at least two angles");
        var items = MediaItems();
        var available = items.Where(f => f.Width > 0).Select(f => f.Id).ToHashSet();
        foreach (ulong id in footage)
            if (!available.Remove(id)) throw new ArgumentException("Expected distinct video sources");
        if (format is { } sequence && SequenceLength(sequence.Id).Numerator == 0 &&
            !Tracks(sequence.Id).Any(t => t.Blocks.Count != 0))
        {
            CreateMulticam(sequence.Id, footage, name, offsets);
            return sequence.Id;
        }
        var first = footage[0];
        var source = items.First(f => f.Id == first);
        int width = format?.Width ?? source.Width, height = format?.Height ?? source.Height;
        var rate = format?.FrameRate ?? source.Rate;
        ValidateFormat(width, height, rate);
        offsets ??= new double[footage.Length];
        if (offsets.Length != footage.Length || offsets.Any(v => !double.IsFinite(v) || v < 0))
            throw new ArgumentException("Invalid camera offsets");
        fixed (ulong* ids = footage)
        fixed (double* values = offsets)
        {
            // The engine owns the undo group, including the new host and its tracks.
            var result = RunEdit(EditOperation.CreateMulticamSequence, new()
            {
                kind = 1, a = (ulong)width, b = (ulong)height, rate = rate,
                enabled = format?.Interlaced == true ? (byte)1 : (byte)0,
                ids = (nint)ids, ids_len = (nuint)footage.Length,
                values = (nint)values, values_len = (nuint)offsets.Length
            }, name);
            if (Native.node_id_is_valid(result.primary) == 0)
                throw new InvalidDataException("Missing destination sequence");
            return result.primary;
        }
    }

    /// <summary>Place a camera group in an existing sequence.</summary>
    public ulong CreateMulticam(ulong host, ReadOnlySpan<ulong> footage, string name, double[]? offsets = null)
    {
        CheckAccess();
        if (footage.Length < 2) throw new ArgumentException("Select at least two angles");
        if (SequenceLength(host).Numerator != 0 || Tracks(host).Any(t => t.Blocks.Count != 0))
            throw new InvalidOperationException("Multicam requires an empty sequence");
        var available = MediaItems().Where(f => f.Width > 0).Select(f => f.Id).ToHashSet();
        foreach (ulong id in footage)
            if (!available.Remove(id)) throw new ArgumentException("Expected distinct video sources");
        offsets ??= new double[footage.Length];
        if (offsets.Length != footage.Length || offsets.Any(v => !double.IsFinite(v) || v < 0))
            throw new ArgumentException("Invalid camera offsets");
        ulong clip;
        fixed (ulong* ids = footage)
        fixed (double* values = offsets)
        {
            var result = RunEdit(EditOperation.CreateMulticamSequence, new()
            {
                a = host, ids = (nint)ids, ids_len = (nuint)footage.Length,
                values = (nint)values, values_len = (nuint)offsets.Length,
                result_ids = (nint)(&clip), result_ids_capacity = 1
            }, name);
            if (result.ids_len != 1 || Native.node_id_is_valid(clip) == 0)
                throw new InvalidDataException("Missing camera clip");
            return clip;
        }
    }

    /// <summary>Switch the selected camera with optional linked cutting.</summary>
    public void SwitchAngle(ulong sequence, Rational time, int index, bool cut)
    {
        var camera = CameraAt(sequence, time) ?? throw new InvalidOperationException("Missing camera clip");
        if ((uint)index >= camera.Angles.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (camera.Current == index) return;
        RunEdit(EditOperation.SwitchMulticam, new()
        {
            a = camera.Clip, kind = index, enabled = cut ? (byte)1 : (byte)0, rate = time
        }, "");
    }
}
