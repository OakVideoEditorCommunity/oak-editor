using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Translate a sequence playhead to the time domain used by this clip’s animation.</summary>
    public Rational KeyframeTime(ulong sequence, ulong clip, Rational playhead, bool mediaTime) =>
        session.KeyframeTime(sequence, clip, playhead, mediaTime);
}
