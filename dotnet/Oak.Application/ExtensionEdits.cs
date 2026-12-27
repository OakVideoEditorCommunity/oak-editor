using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    private bool extensionGroup, extensionChanged;

    /// <summary>Reserve the document for a labelled group of extension edits.</summary>
    public void BeginExtensionGroup(string label)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Transaction conflict");
        session.BeginEditGroup(label);
        extensionGroup = true;
        extensionChanged = false;
    }

    /// <summary>Apply one validated proposal within the active group and return its receipt.</summary>
    public JsonObject ExecuteExtensionEdit(EditProposal plan)
    {
        if (!extensionGroup || parameterGesture) throw new InvalidOperationException("No active transaction");
        ulong id = plan.Sequence.Id;
        session.SelectSequence(id);
        if (plan.Track is not ulong track)
        {
            session.AddTrack(plan.Media);
            extensionChanged = true;
            var added = Tracks(id).Single(t => t.Media == plan.Media && t.Index == plan.Index);
            return new JsonObject { ["track"] = Key(added.Id) };
        }
        var targets = new HashSet<ulong> { track };
        var rate = plan.Sequence.FrameRate;
        var point = new Rational(checked(plan.Frame * rate.Denominator), rate.Numerator);
        if (EditorSession.TargetClips(Tracks(id), targets, point) is not [var clip] || clip != plan.Clip ||
            session.SplitTargets(id, targets, plan.Frame) != 1) throw new InvalidOperationException("Invalid cut");
        extensionChanged = true;
        var blocks = Tracks(id).Single(t => t.Id == track).Blocks;
        var right = blocks.Single(b => b.IsClip && (Int128)b.Start.Numerator * point.Denominator == (Int128)point.Numerator * b.Start.Denominator);
        return new JsonObject { ["clips"] = new JsonArray(Key(clip), Key(right.Id)) };
    }

    /// <summary>Commit or roll back the group before allowing ordinary document commands again.</summary>
    public void FinishExtensionGroup(bool commit)
    {
        if (!extensionGroup) return;
        session.FinishEditGroup(commit && extensionChanged);
        extensionGroup = false;
        if (commit && extensionChanged)
        {
            Revision++;
            dirty = true;
            journal.Invalidate();
            Edited?.Invoke();
        }
        ObserveProxy();
    }
}
