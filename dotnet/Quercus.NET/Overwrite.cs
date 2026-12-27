namespace Quercus;

public sealed partial class EditorSession
{
    /// <summary>Prepare half-open frame ranges within the caller's undo group.
    /// Never follow a link onto an untargeted lane or cut a moving clip.
    /// Group simultaneous cuts so the engine pairs the surviving A/V halves.</summary>
    public void ClearOverwrites(ulong sequence, IEnumerable<(ulong Track, long Start, long End)> ranges,
        IReadOnlySet<ulong>? excluded = null)
    {
        CheckAccess();
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var lanes = Tracks(sequence).ToDictionary(t => t.Id);
        var merged = new List<(ulong Track, long Start, long End)>();
        foreach (var range in ranges.OrderBy(r => r.Track).ThenBy(r => r.Start))
        {
            CheckTitleRange(rate, range.Start, range.End);
            if (!lanes.TryGetValue(range.Track, out var lane) || lane.Locked || lane.Media == TrackMedia.Subtitle)
                throw new InvalidOperationException("Invalid overwrite destination");
            if (merged.Count > 0 && merged[^1].Track == range.Track && merged[^1].End >= range.Start)
                merged[^1] = (range.Track, merged[^1].Start, Math.Max(merged[^1].End, range.End));
            else merged.Add(range);
        }
        var cuts = new SortedDictionary<long, HashSet<ulong>>();
        // Exclude moving clips from the material being overwritten.
        bool Stationary(ulong id) => excluded?.Contains(id) != true;
        // Rebuild spans after cuts because splitting can replace block IDs.
        ClipMove.Span[] Snapshot(IEnumerable<TimelineTrack> tracks) =>
            ClipMove.Spans(tracks.ToArray(), rate, new HashSet<ulong>());
        var original = Snapshot(lanes.Values).ToLookup(b => b.Track);
        var transitions = new HashSet<ulong>();
        foreach (var (track, start, end) in merged)
        foreach (var block in original[track])
        {
            if (!Stationary(block.Id) || block.Start >= end || block.End <= start) continue;
            if (!block.IsClip)
            {
                if (block.Transition == null) throw new InvalidOperationException("Cannot overwrite a non-clip block");
                transitions.Add(block.Id);
                continue;
            }
            // Collect target lanes by boundary so coincident cuts share one operation.
            void Cut(long frame)
            {
                if (!cuts.TryGetValue(frame, out var targets)) cuts[frame] = targets = [];
                targets.Add(track);
            }
            if (block.Start < start) Cut(start);
            if (block.End > end) Cut(end);
        }
        foreach (var id in transitions) EditTransition(sequence, id, null);
        foreach (var (frame, targets) in cuts)
        {
            // A previous split may have replaced the right-hand clip ID.
            var point = new Rational(checked(frame * rate.Denominator), rate.Numerator);
            var ids = TargetClips(Tracks(sequence), targets, point).Where(Stationary).ToArray();
            if (ids.Length != targets.Count) throw new InvalidOperationException("Invalid overwrite boundary");
            SplitSelected(ids, frame);
        }
        var live = cuts.Count == 0 && transitions.Count == 0 ? original : Snapshot(Tracks(sequence)).ToLookup(b => b.Track);
        foreach (var (track, start, end) in merged)
        foreach (var block in live[track])
        {
            if (!Stationary(block.Id) || block.Start >= end || block.End <= start) continue;
            if (!block.IsClip || block.Start < start || block.End > end)
                throw new InvalidOperationException("Overwrite did not split exactly");
            RunEdit(EditOperation.DeleteClip, new() { a = block.Id }, "");
        }
    }
}
