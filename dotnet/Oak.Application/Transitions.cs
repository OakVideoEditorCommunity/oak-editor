using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Create a transition between specified neighbors and return its ID.</summary>
    public ulong AddTransition(ulong sequence, ulong previous, ulong next, Rational width, TransitionStyle style)
    {
        ulong id = 0;
        Change(() => id = session.AddTransition(sequence, previous, next, width, style));
        return id;
    }

    /// <summary>Change transition details or request removal with null.</summary>
    public void EditTransition(ulong sequence, ulong id, TransitionInfo? change) =>
        Change(() => session.EditTransition(sequence, id, change));
}
