namespace Quercus;

public enum SyncMethod { SourceTime, Waveform, WaveformAndSpeed }

/// <summary>Immutable source windows can be analysed off the editor thread.
/// Only the editor thread may collect the windows and apply their offsets.</summary>
public readonly record struct SyncWindow(ulong Clip, Rational Start, Rational MediaIn, Rational? Timecode, AudioSource? Audio);
public readonly record struct SyncPosition(ulong Clip, Rational Start, double Speed);

public static unsafe class Synchronization
{
    /// <summary>Express rational alignment boundaries in seconds.</summary>
    private static double Seconds(Rational value) => (double)value.Numerator / value.Denominator;

    /// <summary>Derive camera offsets relative to the available source timecodes.</summary>
    public static double[] CameraTimecodes(Rational[] codes)
    {
        if (codes.Length < 2 || codes.Any(c => c.Denominator <= 0))
            throw new ArgumentException("Invalid timecodes");
        var times = codes.Select(Seconds).ToArray();
        double earliest = times.Min();
        return times.Select(t => t - earliest).ToArray();
    }

    /// <summary>Align camera recordings by their audio envelopes.</summary>
    public static double[] CameraAudio(Footage[] items, CancellationToken cancel,
        int[]? streams = null, IProgress<(int Index, bool Done)>? progress = null)
    {
        if (items.Length < 2 || streams != null && streams.Length != items.Length)
            throw new ArgumentException("Invalid camera selection");
        // Match inspects at most 14,400 windows of 50 ms. Do not demux hours of
        // interleaved video beyond that prefix, even for a single mono stream.
        // Read the chosen stream for a specific camera.
        double[] Read(int index, int ordinal)
        {
            var item = items[index];
            var source = new AudioSource(item.Path, 0, Math.Min(720, Seconds(item.Length)), 1, false);
            return Envelope(source, Waveform.ExtractCore(item.Path, ordinal, cancel, 720), cancel);
        }
        return AlignCameras(items, streams, Read, cancel, progress);
    }

    /// <summary>Propagate offsets through matching camera pairs so indirect overlap can establish
    /// synchronization.</summary>
    internal static double[] AlignCameras(Footage[] items, int[]? streams, Func<int, int, double[]> read,
        CancellationToken cancel, IProgress<(int Index, bool Done)>? progress)
    {
        // Use confirmed angles as additional references. Two cameras may
        // share a good signal even when one cannot hear the first camera.
        var positions = new double[items.Length];
        var cache = new Dictionary<(int, int), double[]?>();
        // Offer each available stream of a camera as a possible match.
        IEnumerable<double[]> Signals(int index)
        {
            for (int track = 0; track < (streams?[index] ?? 1); track++)
            {
                cancel.ThrowIfCancellationRequested();
                if (!cache.TryGetValue((index, track), out var signal))
                {
                    try
                    {
                        signal = read(index, track);
                        if (signal.Length < 6 || signal.Max() == signal.Min()) signal = null;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
                    { signal = null; }
                    cache[(index, track)] = signal;
                }
                cancel.ThrowIfCancellationRequested();
                if (signal != null) yield return signal;
            }
        }

        // Try candidate signals against an already aligned reference.
        bool TryPair(int reference, int candidate)
        {
            foreach (var next in Signals(candidate))
            foreach (var first in Signals(reference))
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    // Match disallows negative starts. Subtract the search
                    // margin before composing offsets along the camera graph.
                    var match = Match(first, next, new(601, 1), items[candidate].Id, false);
                    positions[candidate] = positions[reference] + Seconds(match.Start) - 601;
                    return true;
                }
                catch (InvalidDataException) { /* Try another microphone. */ }
            }
            return false;
        }

        // Identify the unmatched recording by filename rather than its full path.
        InvalidDataException Missing(int i) => new(Path.GetFileName(items[i].Path));
        cancel.ThrowIfCancellationRequested();
        progress?.Report((0, false));
        if (!Signals(0).Any()) throw Missing(0);
        progress?.Report((0, true));
        var aligned = new List<int> { 0 };
        var pending = Enumerable.Range(1, items.Length - 1).ToList();
        for (int r = 0; r < aligned.Count && pending.Count > 0; r++)
        {
            foreach (int i in pending.ToArray())
            {
                progress?.Report((i, false));
                if (!TryPair(aligned[r], i)) continue;
                cancel.ThrowIfCancellationRequested();
                pending.Remove(i);
                aligned.Add(i);
                progress?.Report((i, true));
            }
        }
        cancel.ThrowIfCancellationRequested();
        if (pending.Count > 0) throw Missing(pending[0]);
        double earliest = positions.Min();
        return positions.Select(t => t - earliest).ToArray();
    }

    /// <summary>Align clips with usable source timecode and account for media in points.</summary>
    public static SyncPosition[] SourceTimes(IReadOnlyList<SyncWindow> clips)
    {
        var available = clips.Where(c => c.Timecode != null).ToArray();
        if (available.Length < 2) throw new InvalidOperationException("Select at least two clips with source timecode");
        var anchor = available.MinBy(c => Seconds(c.Start)).Start;
        // Pass the embedded start time and trimmed media offset together.
        static SourceClip Source(SyncWindow c) => new()
            { source_start_time = c.Timecode!.Value, media_in = c.MediaIn, has_source_start_time = 1 };
        var reference = Source(available.MinBy(c => Seconds(c.Timecode!.Value) + Seconds(c.MediaIn)));
        var result = new List<SyncPosition>();
        foreach (var clip in available)
        {
            var candidate = Source(clip);
            var p = Native.audio_place_by_source_time(&reference, &candidate, anchor);
            if (p.valid == 0) throw new InvalidOperationException("Invalid source timecode");
            result.Add(new(clip.Clip, p.timeline_in, 1));
        }
        return result.ToArray();
    }

    // Resample cached peaks into 50 ms windows. A common virtual sample
    // rate makes offsets comparable across 44.1 kHz and 48 kHz sources.
    /// <summary>Extract a timing envelope over the usable waveform window.</summary>
    internal static double[] Envelope(AudioSource source, Waveform wave, CancellationToken cancel)
    {
        if (source.Reversed || source.Speed <= 0 || source.Duration <= 0)
            throw new InvalidOperationException("Unsupported audio range");
        var envelope = new double[checked((int)Math.Ceiling(source.Duration * 20))];
        for (int i = 0; i < envelope.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var peak = wave.Range(source.Time(i / 20d), source.Time(Math.Min(source.Duration, (i + 1) / 20d)));
            envelope[i] = Math.Max(Math.Abs(peak.Low), Math.Abs(peak.High));
        }
        return envelope;
    }

    /// <summary>Estimate relative alignment against an anchor with optional speed correction.</summary>
    internal static SyncPosition Match(double[] first, double[] next, Rational anchor, ulong id, bool speed)
    {
        // With only two overlapping samples Pearson correlation can be
        // exactly 1 even for unrelated clips. Keep at least half a short
        // clip or five seconds of a long clip. Bound each native search.
        int n = Math.Min(first.Length, 14400), m = Math.Min(next.Length, 14400);
        int shorter = Math.Min(n, m);
        if (shorter < 6) throw new InvalidDataException("Audio selection is too short");
        int radius = Math.Min(12000, shorter - Math.Min(100, Math.Max(6, (shorter + 1) / 2)));
        fixed (double* a = first, b = next)
        {
            var offset = Native.audio_estimate_envelope_offset(a, (nuint)n, b, (nuint)m,
                null, 0, null, 0, 2400, radius);
            double factor = 1;
            // The fastest resampling pass is also the shortest. Reserve
            // enough overlap after resampling for every tested speed.
            int minimum = Math.Min(Math.Min(n, 1200), (int)(Math.Min(m, 1200) / 1.34));
            if (speed && minimum >= 20 && (offset.valid == 0 || offset.confidence < .6))
            {
                var stretched = Native.audio_estimate_stretch_offset(a, (nuint)Math.Min(n, 1200), b, (nuint)Math.Min(m, 1200),
                    null, 0, null, 0, 2400, Math.Min(600, minimum - Math.Min(100, Math.Max(20, (minimum + 1) / 2))), .75, 1.34, .005);
                if (stretched.valid != 0 && stretched.confidence > (offset.valid == 0 ? 0 : offset.confidence))
                {
                    factor = stretched.rate;
                    offset.offset_samples = stretched.offset_samples;
                    offset.confidence = stretched.confidence;
                    offset.valid = 1;
                }
            }
            // A peak later in the candidate needs an earlier timeline start.
            var placement = Native.audio_place_by_waveform_offset(anchor, checked(-offset.offset_samples), 48000);
            if (offset.valid == 0 || !(offset.confidence >= .6) || placement.valid == 0 || placement.timeline_in.Numerator < 0)
                throw new InvalidDataException("Unable to align audio within timeline");
            return new(id, placement.timeline_in, factor);
        }
    }

    /// <summary>Align the selected clips using audio evidence and cancellable waveform
    /// extraction.</summary>
    public static SyncPosition[] Waveforms(IReadOnlyList<SyncWindow> clips, bool speed, CancellationToken cancel)
    {
        var available = clips.Where(c => c.Audio != null).OrderBy(c => Seconds(c.Start)).ToArray();
        if (available.Length < 2) throw new InvalidOperationException("Select at least two audio clips");
        // Extract one waveform before slicing it to the requested source window.
        double[] Read(AudioSource source) => Envelope(source, Waveform.Extract(source.Path, cancel: cancel), cancel);
        return Align(available, Read, speed, cancel);
    }

    /// <summary>Match available signals to the alignment reference while observing cancellation.</summary>
    internal static SyncPosition[] Align(SyncWindow[] available, Func<AudioSource, double[]> read,
        bool speed, CancellationToken cancel)
    {
        var reference = available[0];
        var first = read(reference.Audio!);
        var result = new List<SyncPosition>();
        foreach (var clip in available.Skip(1))
        {
            try
            {
                var next = read(clip.Audio!);
                cancel.ThrowIfCancellationRequested();
                result.Add(Match(first, next, reference.Start, clip.Clip, speed));
            }
            catch (InvalidDataException) { /* A silent or unusable candidate cannot veto valid matches. */ }
        }
        if (result.Count == 0) throw new InvalidOperationException("No matching audio");
        return result.ToArray();
    }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Query the number of candidate audio streams for a source.</summary>
    public int AudioStreamCount(ulong id) => Native.footage_audio_stream_count(project, id);

    /// <summary>Capture selected media ranges and the metadata required by the chosen sync
    /// method.</summary>
    public SyncWindow[] SyncWindows(ulong sequence, ulong[] selection, SyncMethod method)
    {
        var tracks = Tracks(sequence);
        var remaining = ResolveSelection(tracks, selection, LinkedBlocks).ToHashSet();
        var windows = new List<SyncWindow>();
        // Treat each linked A/V group as one source. Prefer its audio clip
        // for waveform extraction and retain the linkage on movement.
        foreach (var block in tracks.SelectMany(t => t.Blocks).OrderByDescending(b => b.Audio != null))
        {
            if (!remaining.Contains(block.Id) || block.FootageId is not ulong id) continue;
            Rational start;
            bool known = Native.footage_source_start_time(project, id, &start) != 0;
            if (method == SyncMethod.SourceTime ? !known : block.Audio == null) continue;
            windows.Add(new(block.Id, block.Start, block.MediaIn, known ? start : null, block.Audio));
            remaining.ExceptWith(ResolveSelection(tracks, [block.Id], LinkedBlocks));
        }
        return windows.ToArray();
    }

    /// <summary>Apply the measured alignment in the target sequence’s frame domain.</summary>
    public void ApplySync(ulong sequence, IReadOnlyList<SyncPosition> positions)
    {
        ActivateSequence(sequence);
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        BeginEditGroup("Synchronize clips");
        try
        {
            foreach (var position in positions)
            {
                if (position.Start.Numerator < 0 || position.Start.Denominator <= 0 ||
                    !double.IsFinite(position.Speed) || position.Speed <= 0)
                    throw new InvalidOperationException("Invalid alignment");
                var plan = PlanMove(sequence, [position.Clip]);
                if (position.Speed != 1)
                {
                    var tracks = Tracks(sequence);
                    double speed = Native.block_speed(project, position.Clip) * position.Speed;
                    foreach (var linked in plan.Moving)
                    {
                        var source = Native.block_footage(project, linked.Id);
                        if (Native.node_id_is_valid(source) == 0 || Native.block_reversed(project, linked.Id) != 0 ||
                            Native.block_speed(project, linked.Id) != Native.block_speed(project, position.Clip))
                            throw new InvalidOperationException("Incompatible linked media");
                        bool video = tracks.Single(t => t.Id == linked.Track).Media == TrackMedia.Video;
                        var duration = video ? Native.footage_video_stream_length(project, source, 0) :
                            Native.footage_duration(project, source);
                        if ((linked.End - linked.Start) * speed > SourceFrames(duration, rate, Native.block_media_in(project, linked.Id)))
                            throw new InvalidOperationException("Speed exceeds available media");
                    }
                    ClipCommand(sequence, [position.Clip], EditOperation.SetClipsSpeed, speed: speed);
                    plan = PlanMove(sequence, [position.Clip]);
                }
                var block = plan.Moving.Single(b => b.Id == position.Clip);
                long frame = checked((long)Math.Round((double)position.Start.Numerator / position.Start.Denominator *
                    rate.Numerator / rate.Denominator, MidpointRounding.AwayFromZero));
                plan.ApplySyncMove(this, frame - block.Start);
            }
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }
}
