using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public Rational KeyframeTime(ulong sequence, ulong clip, Rational playhead, bool mediaTime) =>
        session.KeyframeTime(sequence, clip, playhead, mediaTime);
}
