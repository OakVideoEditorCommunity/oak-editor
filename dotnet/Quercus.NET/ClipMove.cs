namespace Quercus;

/// <summary>Overwrite moves on the sequence frame grid.</summary>
public sealed class ClipMove
{
    public readonly record struct Span(ulong Id, ulong Track, long Start, long End, bool Locked, bool IsClip)
    {
        // The frame grid is only a drag preview. Include exact boundaries in
        // snapshot equality, even when a sub-frame edit rounds to the same pixel.
        internal TransitionInfo? Transition { get; init; }
        internal (Rational Start, Rational End)? Exact { get; init; }
    }
    private readonly Span[] all;
    private readonly Span[] moving;
    private readonly HashSet<ulong> ids;
    private readonly Dictionary<ulong, Span[]> occupied;
    private readonly Dictionary<ulong, ulong[]> links = [];
    private readonly long[] anchors;
    private readonly long[] edges;
    private readonly long min, max;
    private readonly EditorSession? owner;
    private readonly ulong sequence;
    internal ulong Sequence => sequence;
    private readonly Rational rate;
    private readonly (ulong Id, TrackMedia Media, int Index, bool Locked)[] layout;
    /// <summary>Capture track identity, position, media kind and locks for stale-plan checks.</summary>
    private static (ulong, TrackMedia, int, bool)[] Layout(IEnumerable<TimelineTrack> tracks) =>
        tracks.Select(t => (t.Id, t.Media, t.Index, t.Locked)).ToArray();
    public IReadOnlyList<Span> Moving { get; }

    /// <summary>Bind the moving selection to its original session and sequence layout.</summary>
    internal ClipMove(ulong sequence, Rational rate, Span[] all, IEnumerable<ulong> selected, EditorSession? owner = null, IReadOnlyList<TimelineTrack>? tracks = null)
    {
        this.owner = owner;
        layout = Layout(tracks ?? []);
        this.sequence = sequence;
        this.rate = rate;
        this.all = all;
        ids = selected.ToHashSet();
        moving = all.Where(b => ids.Contains(b.Id)).ToArray();
        if (ids.Count == 0 || moving.Length != ids.Count || moving.Any(b => b.Locked || !b.IsClip))
            throw new InvalidOperationException("Missing or locked clip");
        foreach (var track in moving.GroupBy(b => b.Track))
        {
            long end = 0;
            foreach (var block in track.OrderBy(b => b.Start))
            {
                if (block.Start < end || block.End <= block.Start)
                    throw new InvalidOperationException("Overlapping or empty selection");
                end = block.End;
            }
        }
        Moving = Array.AsReadOnly(moving);
        if (owner != null)
            foreach (var block in moving) links[block.Id] = owner.LinkedBlocks(block.Id).Order().ToArray();
        var stationary = all.Where(b => !ids.Contains(b.Id)).ToArray();
        occupied = stationary.GroupBy(b => b.Track).ToDictionary(g => g.Key, g => g.OrderBy(b => b.Start).ToArray());
        anchors = stationary.SelectMany(b => new[] { b.Start, b.End }).Append(0).Distinct().Order().ToArray();
        edges = moving.SelectMany(b => new[] { b.Start, b.End }).Distinct().ToArray();
        min = -moving.Min(b => b.Exact is { } x ? Grid(x.Start, rate, false, false) : b.Start);
        max = long.MaxValue / rate.Denominator - moving.Max(b => b.End);
    }

    /// <summary>Convert rational boundaries with integer arithmetic and the requested edge
    /// rounding.</summary>
    private static long Grid(Rational point, Rational rate, bool strict, bool end)
    {
        Int128 n = (Int128)point.Numerator * rate.Numerator;
        Int128 d = (Int128)point.Denominator * rate.Denominator;
        if (n < 0 || d <= 0 || (strict && n % d != 0)) throw new InvalidOperationException("Off-grid clip");
        return checked((long)(n / d + (end && n % d != 0 ? 1 : 0)));
    }

    /// <summary>Project timeline blocks onto the sequence frame grid for editing.</summary>
    internal static Span[] Spans(IReadOnlyList<TimelineTrack> tracks, Rational rate, IReadOnlySet<ulong>? strict = null) =>
        tracks.Where(t => t.Media != TrackMedia.Subtitle).SelectMany(t => t.Blocks.Select(b =>
            new Span(b.Id, t.Id, Grid(b.Start, rate, strict == null || strict.Contains(b.Id), false), Grid(b.End, rate, strict == null || strict.Contains(b.Id), true), t.Locked, b.IsClip) { Transition = b.Transition })).ToArray();

    /// <summary>Build movement intervals while accounting for off-grid boundaries.</summary>
    internal static Span[] MoveSpans(IReadOnlyList<TimelineTrack> tracks, Rational rate, IReadOnlySet<ulong> ids)
    {
        // Match Quercus rational_to_ts (ties away from zero). Adjacent clips
        // share one rounded boundary, regardless of how the project was timed.
        // Compare the exact remainder with half a frame before rounding.
        long Nearest(Rational time)
        {
            long floor = Grid(time, rate, false, false);
            Int128 d = (Int128)time.Denominator * rate.Denominator;
            return checked(floor + ((Int128)time.Numerator * rate.Numerator % d * 2 >= d ? 1 : 0));
        }
        return tracks.Where(t => t.Media != TrackMedia.Subtitle).SelectMany(t => t.Blocks.Select(b =>
        {
            long start = Grid(b.Start, rate, false, false), end = Grid(b.End, rate, false, true);
            bool exact = start == Grid(b.Start, rate, false, true) && end == Grid(b.End, rate, false, false);
            if (!exact && ids.Contains(b.Id))
            {
                start = Nearest(b.Start);
                end = Nearest(b.End);
            }
            return new Span(b.Id, t.Id, start, end, t.Locked, b.IsClip)
                { Transition = b.Transition, Exact = exact ? null : (b.Start, b.End) };
        })).ToArray();
    }

    public readonly record struct Transfer(ulong Clip, ulong Track);

    // All selected clips of the dragged kind shift by the same lane offset.
    // Linked media of other kinds keep their lane and follow the time delta.
    /// <summary>Map the selection to corresponding lanes relative to the dragged anchor.</summary>
    public Dictionary<ulong, ulong>? Destinations(Transfer target)
    {
        if (!ids.Contains(target.Clip)) return null;
        var leader = moving.Single(b => b.Id == target.Clip);
        var source = layout.Single(t => t.Id == leader.Track);
        var dest = layout.FirstOrDefault(t => t.Id == target.Track);
        if (dest.Id == 0 || dest.Media != source.Media || dest.Locked) return null;
        var result = new Dictionary<ulong, ulong>();
        foreach (var lane in moving.Select(b => b.Track).Distinct())
        {
            var row = layout.Single(t => t.Id == lane);
            if (row.Media != source.Media) continue;
            int index = row.Index + dest.Index - source.Index;
            var next = layout.FirstOrDefault(t => t.Index == index && t.Media == source.Media);
            if (next.Id == 0 || next.Locked) return null;
            result.Add(lane, next.Id);
        }
        return result;
    }

    /// <summary>Choose a feasible displacement near the requested position, preferring eligible snap
    /// points.</summary>
    public long? Preview(long requested, long playhead, long tolerance, Transfer? transfer = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        ArgumentOutOfRangeException.ThrowIfNegative(playhead);
        var lanes = transfer is { } target ? Destinations(target) : null;
        if (transfer != null && lanes == null) return null;
        if (transfer == null && requested == 0) return 0;
        long delta = Math.Max(min, requested);
        if (delta > max) return null;
        // Allow overlap with replaceable clips but exclude locked and unsupported destination blocks.
        bool Clear(long shift)
        {
            foreach (var b in moving)
            {
                ulong track = lanes?.GetValueOrDefault(b.Track, b.Track) ?? b.Track;
                if (!occupied.TryGetValue(track, out var blocks)) continue;
                foreach (var other in blocks)
                {
                    if (other.Start >= b.End + shift) break;
                    if (other.End > b.Start + shift && (other.Locked || (!other.IsClip && other.Transition == null))) return false;
                }
            }
            return true;
        }
        if (tolerance > 0 && requested != 0)
        {
            var options = new HashSet<long>();
            foreach (long edge in edges)
            {
                long position = edge + delta;
                long from = position - tolerance;
                int i = Array.BinarySearch(anchors, from);
                if (i < 0) i = ~i;
                for (; i < anchors.Length && anchors[i] - position <= tolerance; i++)
                    options.Add(anchors[i] - edge);
                if (Math.Abs(playhead - position) <= tolerance) options.Add(playhead - edge);
            }
            foreach (long shift in options.Where(s => s >= min && s <= max)
                         .OrderBy(s => Int128.Abs((Int128)s - delta)).ThenBy(s => s))
                if (Clear(shift)) return shift;
        }
        return Clear(delta) ? delta : null;
    }

    // The engine may shorten an explicit gap when extending a generated
    // clip. Its new duration must fit the same rational grid as the clip.
    /// <summary>Check the proposed edge against each block participating in the trim.</summary>
    internal void ValidateTrim(bool head, long frame)
    {
        foreach (var block in moving)
        {
            long start = head ? frame : block.Start, end = head ? block.End : frame;
            EditorSession.CheckTitleRange(rate, start, end);
            var neighbours = all.Where(b => b.Track == block.Track && b.Id != block.Id &&
                b.Transition?.Previous != block.Id && b.Transition?.Next != block.Id);
            // Keep fractional neighbours on the correct side of an unchanged
            // edge. Their outward-rounded preview can touch the same frame.
            EditorSession.CheckTitleGaps(neighbours.Select(b =>
                b.Exact == null && block.Exact == null ? b :
                b.Start < block.Start ? b with { End = Math.Min(b.End, block.Start) } :
                b with { Start = Math.Max(b.Start, block.End) }), rate, start, end);
        }
    }

    /// <summary>Reject plans for a foreign session or a changed track layout.</summary>
    internal void Validate(EditorSession session)
    {
        if (owner != session) throw new InvalidOperationException("Different project");
        var latest = session.VideoSequences().Single(s => s.Id == sequence);
        var tracks = session.Tracks(sequence);
        if (!latest.FrameRate.Equals(rate) || !Layout(tracks).SequenceEqual(layout) ||
            !MoveSpans(tracks, rate, ids).SequenceEqual(all) ||
            links.Any(p => !session.LinkedBlocks(p.Key).Order().SequenceEqual(p.Value)))
            throw new InvalidOperationException("Timeline changed or occupied");
    }

    // Automated sync already owns a transaction and must never destroy neighbours.
    /// <summary>Apply synchronization motion only after checking the original selection.</summary>
    internal void ApplySyncMove(EditorSession session, long delta)
    {
        if (delta == 0) return;
        Validate(session);
        if (Preview(delta, 0, 0) != delta || moving.Any(b => occupied.TryGetValue(b.Track, out var blocks) &&
            blocks.Any(other => other.Start < b.End + delta && other.End > b.Start + delta)))
            throw new InvalidOperationException("Sync destination occupied");
        session.CommitMove(moving[0], moving.Skip(1).Select(b => b.Id).ToArray(), delta);
    }

    /// <summary>Commit the planned move with optional lane transfer and caption replacement.</summary>
    public void Apply(EditorSession session, long delta, Transfer? transfer = null,
        (Captions Before, Captions After)? captions = null)
    {
        if (delta == 0 && transfer == null && captions == null) return;
        Validate(session);
        if (Preview(delta, 0, 0, transfer) != delta) throw new InvalidOperationException("Destination occupied");
        var lanes = transfer is { } target ? Destinations(target)! : [];
        var destinations = moving.Select(b => (Track: lanes.GetValueOrDefault(b.Track, b.Track), Start: b.Start + delta, End: b.End + delta)).ToArray();
        session.SelectSequence(sequence);
        session.BeginEditGroup("Move clips");
        try
        {
            if (captions is { } edit) session.ReplaceCaptions(sequence, edit.Before, edit.After);
            if (delta != 0 || transfer != null)
            {
                // Transitions overlay their inputs. A fade or an intact pair travels
                // with its clips. Opening or overwriting a seam removes it atomically.
                // Test strict interval overlap so neighboring clips sharing an edge survive.
                bool Touched(Span b) => destinations.Any(d => d.Track == b.Track &&
                    d.Start < b.End && d.End > b.Start);
                var restore = new List<TransitionInfo>();
                foreach (var block in all)
                {
                    if (block.Transition is not { } t) continue;
                    bool left = ids.Contains(t.Previous), right = ids.Contains(t.Next);
                    if (!left && !right && !Touched(block)) continue;
                    session.EditTransition(sequence, block.Id, null);
                    if ((left || t.Previous == 0) && (right || t.Next == 0)) restore.Add(t);
                }
                // Splitting at a rounded boundary would erase part of a neighbour.
                // Quercus places fractional ranges with its rational overwrite command.
                if (!all.Any(b => b.Exact != null && (ids.Contains(b.Id) || Touched(b))))
                    session.ClearOverwrites(sequence, destinations, ids);
                // The ABI rehomes only the leader. Vacate outer lanes first so
                // an inner clip never overwrites a selected neighbour.
                // Translate a stable lane ID to its captured index.
                int Index(ulong lane) => layout.Single(t => t.Id == lane).Index;
                foreach (var (lane, dest) in lanes.OrderByDescending(p => Index(p.Key) * Math.Sign(Index(p.Value) - Index(p.Key))))
                    foreach (var block in moving.Where(b => b.Track == lane))
                        session.CommitMove(block with { Track = dest }, [], delta);
                var followers = moving.Where(b => !lanes.ContainsKey(b.Track)).ToArray();
                if (delta != 0 && followers.Length > 0)
                    session.CommitMove(followers[0], followers.Skip(1).Select(b => b.Id).ToArray(), delta);
                foreach (var t in restore) session.RestoreTransition(t);
            }
        }
        catch { session.FinishEditGroup(false); throw; }
        session.FinishEditGroup(true);
    }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Snapshot the sequence and optionally expand clip links once at drag start.</summary>
    public ClipMove PlanMove(ulong sequence, IEnumerable<ulong> selected, bool followLinks = true)
    {
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var tracks = Tracks(sequence);
        var ids = ResolveSelection(tracks, selected, followLinks ? LinkedBlocks : _ => []);
        return new(sequence, rate, ClipMove.MoveSpans(tracks, rate, ids.ToHashSet()), ids, this, tracks);
    }

    /// <summary>Return linked selection IDs without committing a move.</summary>
    public ulong[] LinkedSelection(ulong sequence, IEnumerable<ulong> selected) =>
        ResolveSelection(Tracks(sequence), selected, LinkedBlocks);

    /// <summary>Resolve selected blocks and their optional link closure against the same track
    /// snapshot.</summary>
    internal static ulong[] ResolveSelection(IReadOnlyList<TimelineTrack> tracks, IEnumerable<ulong> selected,
        Func<ulong, IReadOnlyList<ulong>> links)
    {
        var available = tracks.Where(t => !t.Locked && t.Media != TrackMedia.Subtitle)
            .SelectMany(t => t.Blocks).Where(b => b.IsClip).Select(b => b.Id).ToHashSet();
        var ids = selected.ToHashSet();
        if (ids.Count == 0) throw new InvalidOperationException("Empty selection");
        var pending = new Queue<ulong>(ids);
        while (pending.TryDequeue(out var id))
        {
            if (!available.Contains(id)) throw new InvalidOperationException("Missing or locked clip");
            foreach (var linked in links(id))
                if (ids.Add(linked)) pending.Enqueue(linked);
        }
        return ids.ToArray();
    }

    /// <summary>Pass the primary clip and pinned companion IDs to the native move command.</summary>
    internal void CommitMove(ClipMove.Span first, ulong[] others, long delta)
    {
        fixed (ulong* ids = others)
            RunEdit(EditOperation.MoveClipWithLinks, new()
            {
                a = first.Id, b = first.Track, new_frame = checked(first.Start + delta),
                ids = (nint)ids, ids_len = (nuint)others.Length
            }, "");
    }
}

public sealed partial class EditorSession
{
    /// <summary>Lift or ripple selected clips and their linked partners on unlocked tracks.</summary>
    public void DeleteClips(ulong sequence, IEnumerable<ulong> selected, bool ripple = false, bool followLinks = true)
    {
        var tracks = Tracks(sequence);
        var ids = ResolveSelection(tracks, selected, followLinks ? LinkedBlocks : _ => []);
        if (!ripple) { CommitDelete(ids); return; }
        // Remove the last selected clips first. Deleting an entire track
        // should not repeatedly move and record every remaining clip.
        var removing = ids.ToHashSet();
        CommitDelete(tracks.SelectMany(t => t.Blocks.Reverse()).Select(b => b.Id).Where(removing.Contains), true);
    }

    /// <summary>Apply mixed caption and media deletion as one history operation.</summary>
    public void DeleteSelection(ulong sequence, ulong[] clips, Guid[] cues, bool ripple)
    {
        if (cues.Length == 0) { DeleteClips(sequence, clips, ripple, followLinks: false); return; }
        var before = ReadCaptions(sequence);
        var after = before.RemoveCues(cues);
        if (clips.Length == 0) { ReplaceCaptions(sequence, before, after); return; }
        var tracks = Tracks(sequence);
        var ids = ResolveSelection(tracks, clips, _ => []).ToHashSet();
        // Include both edit types in one native transaction and one journal entry.
        CommitDelete(tracks.SelectMany(t => t.Blocks.Reverse()).Select(b => b.Id).Where(ids.Contains),
            ripple, () => ReplaceCaptions(sequence, before, after));
    }

    /// <summary>Coordinate optional companion edits with deletion and ripple behavior.</summary>
    internal void CommitDelete(IEnumerable<ulong> ids, bool ripple = false, Action? first = null)
    {
        BeginEditGroup(ripple ? "Ripple delete linked clips" : "Delete linked clips");
        try
        {
            first?.Invoke();
            foreach (ulong id in ids)
                RunEdit(ripple ? EditOperation.RippleDeleteClip : EditOperation.DeleteClip, new() { a = id }, "");
        }
        catch
        {
            FinishEditGroup(false);
            throw;
        }
        FinishEditGroup(true);
    }
}
