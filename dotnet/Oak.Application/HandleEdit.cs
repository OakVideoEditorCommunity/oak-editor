using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    // Corners can change two crop margins at once. Both writes belong to
    // one undo step, and no intermediate state may reach the journal.
    /// <summary>Apply coupled handle parameters together so dragging a corner does not expose a partially
    /// updated rectangle.</summary>
    public void ApplyHandleEdit(EffectGraph view, ulong node, string label,
        IReadOnlyDictionary<string, string> changes)
    {
        if (changes.Count == 0) return;
        var fields = session.Parameters(view, node);
        BeginExtensionGroup(label);
        try
        {
            var current = view;
            foreach (var (id, value) in changes)
            {
                var field = fields.Single(f => f.Element < 0 ? f.Id == id : $"{f.Id}[{f.Element}]" == id);
                if (field.Keys.Count != 0) throw new InvalidOperationException("Animated parameter");
                if (field.Value == value) continue;
                session.SetParameter(current, node, field.Id, field.Element, value);
                extensionChanged = true;
                current = session.Graph(view.Sequence, view.Clip);
            }
            FinishExtensionGroup(true);
        }
        catch
        {
            FinishExtensionGroup(false);
            throw;
        }
    }
}
