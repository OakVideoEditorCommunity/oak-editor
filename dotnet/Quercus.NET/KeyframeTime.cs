namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// Use the same half-open clip interval as playback. Video keys follow
    /// the source clock, including edits to speed, direction and media in.
    public Rational KeyframeTime(ulong sequence, ulong clip, Rational playhead, bool mediaTime)
    {
        CheckAccess();
        var track = Tracks(sequence).FirstOrDefault(t => t.Blocks.Any(b => b.Id == clip && b.IsClip))
            ?? throw new ArgumentException("Clip does not belong to the sequence", nameof(clip));
        var block = track.Blocks.Single(b => b.Id == clip);
        if (track.Locked) throw new InvalidOperationException("Clip track locked");
        if (playhead.Denominator <= 0 ||
            (Int128)playhead.Numerator * block.Start.Denominator < (Int128)block.Start.Numerator * playhead.Denominator ||
            (Int128)playhead.Numerator * block.End.Denominator >= (Int128)block.End.Numerator * playhead.Denominator)
            throw new ArgumentOutOfRangeException(nameof(playhead), "Playhead is outside the clip");
        return mediaTime ? Native.block_media_time(project, clip, playhead) : playhead;
    }
}
