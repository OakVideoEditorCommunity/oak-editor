namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Route the selected source streams to their insert or overwrite destinations.</summary>
    public void EditSource(ulong sequence, ulong source, ulong? video, ulong? audio, long start,
        long length, long offset, bool insert)
    {
        if (start < 0 || length <= 0 || offset < 0) throw new ArgumentOutOfRangeException(nameof(length));
        long end = checked(start + length);
        ActivateSequence(sequence);
        var tracks = Tracks(sequence);
        var lanes = new HashSet<ulong>();
        // Resolve a destination ID to a lane of the requested media kind.
        nuint Lane(ulong? id, TrackMedia kind)
        {
            if (id == null) return 0;
            var track = tracks.Single(t => t.Id == id && t.Media == kind && !t.Locked);
            lanes.Add(track.Id);
            return (nuint)track.Index;
        }
        var v = Lane(video, TrackMedia.Video);
        var a = Lane(audio, TrackMedia.Audio);
        if (lanes.Count == 0) throw new InvalidOperationException("No destination");
        BeginEditGroup(insert ? "Insert footage" : "Overwrite footage");
        try
        {
            if (insert) MakeRoom(sequence, lanes, start, end, true);
            else ClearOverwrites(sequence, lanes.Select(id => (id, start, end)));
            if (video != null && audio != null) PlaceLinked(source, start, end, offset, v, a);
            else if (video != null) PlaceVideo(source, v, start, end, offset);
            else PlaceAudio(source, a, start, end, offset);
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }

    /// <summary>Inside the caller's placement undo group, split both sides
    /// of an overwrite, or push the material after an insert to the right.
    /// Reject partial linked edits before touching a partner on another lane.</summary>
    private void MakeRoom(ulong sequence, IReadOnlySet<ulong> lanes, long start, long end, bool insert)
    {
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        // Recompute spans on affected lanes after earlier timeline changes.
        ClipMove.Span[] Affected()
        {
            var tracks = Tracks(sequence).Where(t => lanes.Contains(t.Id)).ToArray();
            var ids = tracks.SelectMany(t => t.Blocks).Select(b => b.Id).ToHashSet();
            var spans = ClipMove.Spans(tracks, rate, ids)
                .Where(b => b.End > start && (insert || b.Start < end)).ToArray();
            var affected = spans.Select(b => b.Id).ToHashSet();
            if (spans.Any(b => b.Locked || !b.IsClip || LinkedBlocks(b.Id).Any(id => !affected.Contains(id))))
                throw new InvalidOperationException("Edit would separate a linked clip or affect a transition");
            return spans;
        }
        if (Affected().Length == 0) return;
        SplitTargets(sequence, lanes, start);
        if (!insert) SplitTargets(sequence, lanes, end);
        foreach (var block in Affected().OrderByDescending(b => b.Start))
        {
            if (block.Start < start || (!insert && block.End > end))
                throw new InvalidOperationException("Source edit boundary could not be split");
            if (insert) CommitMove(block, [], end - start);
            else RunEdit(EditOperation.DeleteClip, new() { a = block.Id }, "");
        }
    }
}
