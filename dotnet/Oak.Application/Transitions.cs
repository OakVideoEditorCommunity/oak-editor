using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public ulong AddTransition(ulong sequence, ulong previous, ulong next, Rational width, TransitionStyle style)
    {
        ulong id = 0;
        Change(() => id = session.AddTransition(sequence, previous, next, width, style));
        return id;
    }

    public void EditTransition(ulong sequence, ulong id, TransitionInfo? change) =>
        Change(() => session.EditTransition(sequence, id, change));
}
