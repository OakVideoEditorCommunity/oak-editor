namespace Quercus;

public enum TransitionStyle { CrossDissolve, Fade, Wipe, Slide, DipToWhite, Iris, Push, Zoom }

/// <summary>Widths are relative to the cut. A single-sided fade has a zero width and no clip on its open side.</summary>
public sealed record TransitionInfo(ulong Previous, ulong Next, Rational Left, Rational Right, TransitionStyle Style);

public sealed unsafe partial class EditorSession
{
    /// <summary>Read both neighbors and the transition’s timing when the block is a transition.</summary>
    private TransitionInfo? ReadTransition(ulong id)
    {
        ulong previous, next;
        Rational left, right;
        int style;
        return Native.block_transition_info(project, id, &previous, &next, &left, &right, &style) == 0
            ? null : new(previous, next, left, right, (TransitionStyle)style);
    }

    /// <summary>Resolve the owning lane within the selected sequence.</summary>
    private TimelineTrack TransitionLane(ulong sequence, ulong block)
    {
        ActivateSequence(sequence);
        return Tracks(sequence).Single(t => t.Media == TrackMedia.Video && !t.Locked &&
            t.Blocks.Any(b => b.Id == block));
    }

    /// <summary>Check that the requested overlap fits the neighboring clip.</summary>
    private static void CheckWidth(TimelineTrack lane, ulong clip, Rational width)
    {
        if (width.Denominator <= 0 || (clip == 0 ? width.Numerator != 0 : width.Numerator <= 0))
            throw new ArgumentOutOfRangeException(nameof(width));
        if (clip == 0) return;
        var source = lane.Blocks.Single(b => b.IsClip && b.Id == clip);
        if (source.End.Numerator / (decimal)source.End.Denominator -
            source.Start.Numerator / (decimal)source.Start.Denominator + 1e-10m < width.Numerator / (decimal)width.Denominator)
            throw new ArgumentException("Transition exceeds clip duration");
    }

    /// <summary>Create a centered seam, or pass 0 as one neighbor for an edge fade.
    /// Width is the duration on each occupied side of the cut.</summary>
    public ulong AddTransition(ulong sequence, ulong previous, ulong next, Rational width, TransitionStyle style)
    {
        if (!Enum.IsDefined(style) || previous == next) throw new ArgumentException("Invalid transition");
        var lane = TransitionLane(sequence, previous != 0 ? previous : next);
        var left = previous == 0 ? new Rational(0, 1) : width;
        var right = next == 0 ? new Rational(0, 1) : width;
        CheckWidth(lane, previous, left);
        CheckWidth(lane, next, right);
        BeginEditGroup("Add transition");
        ulong id;
        try
        {
            id = RestoreTransition(new(previous, next, left, right, style));
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
        return id;
    }

    // Caller owns the undo transaction, including any relocation of the inputs.
    /// <summary>Recreate the captured transition after a timeline edit.</summary>
    internal ulong RestoreTransition(TransitionInfo info)
    {
        var (previous, next, left, right, style) = info;
        var width = previous == 0 || (next != 0 &&
            (Int128)left.Numerator * right.Denominator > (Int128)right.Numerator * left.Denominator)
            ? right : left;
        var id = previous != 0 && next != 0
            ? RunEdit(EditOperation.AddTransitionAtSeam, new() { a = previous, b = next, rate = width }, "").primary
            : RunEdit(EditOperation.AddTransitionAtEdge, new() {
                a = previous != 0 ? previous : next, start_edge = previous == 0 ? (byte)1 : (byte)0, rate = width }, "").primary;
        if (ReadTransition(id) == null ||
            Native.block_edit_transition(project, id, left, right, (int)style) == 0)
            throw new InvalidOperationException("Cannot create transition");
        return id;
    }

    /// <summary>Replace the transition settings or remove the transition for a null change.</summary>
    public void EditTransition(ulong sequence, ulong id, TransitionInfo? change)
    {
        var lane = TransitionLane(sequence, id);
        var old = lane.Blocks.Single(b => b.Id == id).Transition ?? throw new ArgumentException("Not a transition");
        if (change != null)
        {
            if (old.Previous != change.Previous || old.Next != change.Next || !Enum.IsDefined(change.Style))
                throw new ArgumentException("Stale transition");
            CheckWidth(lane, change.Previous, change.Left);
            CheckWidth(lane, change.Next, change.Right);
        }
        if (Native.block_edit_transition(project, id, change?.Left ?? old.Left, change?.Right ?? old.Right,
            change == null ? -1 : (int)change.Style) == 0)
            throw new InvalidOperationException("Cannot edit transition");
    }
}
