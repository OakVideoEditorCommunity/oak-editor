using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    private bool parameterGesture;
    private (ulong Sequence, ulong Clip, ulong Node, string Input, int Element)? gestureTarget;

    /// <summary>Use the engine's transaction boundary for the entire pointer
    /// gesture, including all intermediate previews. Autosave must see only
    /// the committed state. Extension edits use the same exclusive slot.</summary>
    public void BeginParameterGesture(string label)
    {
        BeginExtensionGroup(label);
        parameterGesture = true;
        gestureTarget = null;
    }

    /// <summary>Group successive inspector previews so a drag can commit or roll back as one
    /// edit.</summary>
    public void PreviewParameter(EffectGraph view, ulong node, EffectParameter field, string value)
    {
        if (!parameterGesture || field.Keys.Count != 0)
            throw new InvalidOperationException("No active static parameter gesture");
        var target = (view.Sequence, view.Clip, node, field.Id, field.Element);
        if (gestureTarget is { } previous && previous != target)
            throw new InvalidOperationException("Parameter changed during drag");
        // Each preview can advance the graph revision. The first write checks
        // the caller's snapshot, subsequent ones use the same live clip.
        var current = gestureTarget == null ? view : session.Graph(view.Sequence, view.Clip);
        session.SetParameter(current, node, field.Id, field.Element, value);
        gestureTarget = target;
        extensionChanged = true;
    }

    /// <summary>Finish only a gesture opened by the parameter editor, preserving unrelated extension
    /// transactions.</summary>
    public void EndParameterGesture(bool commit)
    {
        if (!parameterGesture) return;
        FinishExtensionGroup(commit);
        parameterGesture = false;
        gestureTarget = null;
    }
}
