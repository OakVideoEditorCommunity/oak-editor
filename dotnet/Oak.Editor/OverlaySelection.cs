using Quercus;

internal sealed partial class Workspace
{
    private ulong? selectedEffect;
    private bool effectOverlaySuppressed;
    private bool effectOverlayEventsWired;
    private bool effectOverlayWasPlaying;
    private long effectOverlayRedrawTag = -1;
    private (ulong Clip, ulong Node, long Revision, long Frame)? effectOverlayAttempt;

    /// <summary>Forget the inspected effect and its interactive controls.</summary>
    private void ClearEffectSelection()
    {
        selectedEffect = null;
        effectOverlaySuppressed = false;
        effectOverlayWasPlaying = false;
        effectOverlayAttempt = null;
        effectOverlayRedrawTag = -1;
        sequenceViewer.EndOverlay();
        UpdateEffectSelection();
    }

    /// <summary>Make an effect the current inspector target.</summary>
    private void SelectEffect(ulong id, bool show = true)
    {
        if (graph is not { } view || !CanSelectOverlayNode(view, id)) return;
        if (!effectOverlayEventsWired)
        {
            sequenceViewer.OverlayIdle += SyncSelectedEffectOverlay;
            effectOverlayEventsWired = true;
        }
        bool changed = selectedEffect != id;
        selectedEffect = id;
        effectOverlaySuppressed = false;
        effectOverlayAttempt = null;
        effectOverlayRedrawTag = -1;
        if (changed || sequenceViewer.OverlayEffect != id) sequenceViewer.EndOverlay();
        UpdateEffectSelection();
        if (show) SyncSelectedEffectOverlay();
    }

    /// <summary>Reconcile effect selection with the current graph.</summary>
    private void UpdateEffectSelection()
    {
        foreach (var (id, heading) in effectHeaders)
        {
            heading.Background = selectedEffect == id ? Panels.Accent : Panels.Header;
            heading.Foreground = selectedEffect == id ? Avalonia.Media.Brushes.White : Panels.Text;
        }
    }

    private const string BuiltIn = "org.olivevideoeditor.Olive.";
    /// <summary>Identify effects that expose viewer handles.</summary>
    private static bool HasHandles(string type) =>
        type.StartsWith(BuiltIn, StringComparison.Ordinal) &&
        type[BuiltIn.Length..] is "transform" or "ortho" or "crop" or "text2" or "text3" or "shape"
            or "tile" or "ripple" or "swirl" or "blur" or "ramp" or "checkerboard" or "position" or "cornerpin" or "mask";

    // Source generators are deliberately absent from the reorderable effect
    // stack. They can own viewer controls without becoming removable effects.
    /// <summary>Check whether this node can receive overlay input.</summary>
    private static bool CanSelectOverlayNode(EffectGraph view, ulong id) =>
        view.Effects.Contains(id) || view.Chain.Contains(id) &&
        view.Nodes.Any(n => n.Id == id && n.Role == GraphRole.Effect && HasHandles(n.Type));

    /// <summary>Recognize geometry parameters that affect viewer handles.</summary>
    private static bool GeometryField(string key) => key is
        "pos_in" or "size_in" or "scale_in" or "rot_in" or "anchor_in" or "uniform_scale_in"
        or "left_in" or "top_in" or "right_in" or "bottom_in" or "position_in" or "auto_size_in"
        or "offset_in" or "top_left_in" or "top_right_in" or "bottom_left_in" or "bottom_right_in"
        or "point0_in" or "point1_in" or "radial_center_in";

    /// <summary>Check the current view and selection for overlay support.</summary>
    private bool EffectOverlayEligible(EffectGraph view, GraphNode node) =>
        selected?.Id == view.Sequence && inspectedClip == view.Clip && selectedEffect == node.Id &&
        CanSelectOverlayNode(view, node.Id) && node.Enabled && !view.Locked && (HasHandles(node.Type) || EditorSession.OpenFxEnabled &&
        EditorSession.VideoEffects().Any(type => type.Id == node.Type && type.OpenFx));

    /// <summary>Temporarily hide interaction without losing the selected node.</summary>
    private void SuppressEffectOverlay(bool refresh)
    {
        effectOverlaySuppressed = true;
        effectOverlayAttempt = null;
        sequenceViewer.EndOverlay();
        // Closing viewer controls must leave unapplied caption drafts intact.
        if (refresh) RefreshInspectorEdit(RefreshScope.VideoEffect);
    }

    /// <summary>Switch interactive editing for the inspected effect.</summary>
    private void ToggleEffectOverlay(EffectGraph view, GraphNode node)
    {
        if (sequenceViewer.OverlayEffect == node.Id)
        {
            SuppressEffectOverlay(refresh: true);
            return;
        }
        SelectEffect(node.Id, show: false);
        if (!EffectOverlayEligible(view, node) || selected is not { } sequence ||
            !sequenceViewer.Pending.IsCompleted) return;
        transport.Stop();
        ShowEffectOverlay(view, node, sequence, manual: true);
    }

    /// <summary>Bring viewer handles in line with inspector selection.</summary>
    private void SyncSelectedEffectOverlay()
    {
        try
        {
            if (selectedEffect is not ulong id || effectOverlaySuppressed || eyedropper != null) return;
            if (transport.Active != null)
            {
                effectOverlayWasPlaying = true;
                sequenceViewer.EndOverlay();
                return;
            }
            if (effectOverlayWasPlaying)
            {
                effectOverlayWasPlaying = false;
                effectOverlayRedrawTag = -1;
            }
            if (graph is not { } view) return;
            var node = view.Nodes.SingleOrDefault(candidate => candidate.Id == id);
            if (node == null || !EffectOverlayEligible(view, node))
            {
                if (sequenceViewer.OverlayEffect == id) sequenceViewer.EndOverlay();
                return;
            }
            if (sequenceViewer.OverlayEffect != id && selected is { } sequence)
                ShowEffectOverlay(view, node, sequence, manual: false);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Display the overlay for the chosen node.</summary>
    private void ShowEffectOverlay(EffectGraph view, GraphNode node, Sequence sequence, bool manual)
    {
        if (!EffectOverlayEligible(view, node) || transport.Active != null || !sequenceViewer.Pending.IsCompleted)
            return;
        if (!sequenceViewer.CanBeginOverlay(sequence))
        {
            RequestEffectOverlayFrame();
            return;
        }
        var attempt = (view.Clip, node.Id, view.Revision, sequenceViewer.RequestedTag);
        if (!manual && effectOverlayAttempt == attempt) return;
        effectOverlayAttempt = attempt;
        if (HasHandles(node.Type))
        {
            var block = document.Tracks(sequence.Id).SelectMany(t => t.Blocks)
                .Single(b => b.Id == view.Clip && b.IsClip);
            var time = SequenceTime(sequence, sequenceViewer.Position);
            if (!block.Enabled || (Int128)time.Numerator * block.Start.Denominator < (Int128)block.Start.Numerator * time.Denominator ||
                (Int128)time.Numerator * block.End.Denominator >= (Int128)block.End.Numerator * time.Denominator) return;
            var fields = document.Parameters(view, node.Id)
                .Where(f => node.Type == BuiltIn + "mask" ? f.Id == "points_in" && f.Element >= 0
                    : f.Element == -1 && GeometryField(f.Id)).ToArray();
            if (fields.Any(f => f.Keys.Count != 0 || node.Inputs.Any(i => i.Id == f.Id && i.Connected)))
            {
                if (manual) status.Text = Labels.Translate("ui.OverlaySelection.edit_animated_or_connected_parameters_in", "Edit animated or connected parameters in the inspector");
                return;
            }
            var values = fields.ToDictionary(f => f.Element < 0 ? f.Id : $"points_in[{f.Element}]", f => f.Value);
            string kind = node.Type[BuiltIn.Length..];
            if (kind == "text3")
            {
                if (document.Title(view)?.Node != node.Id) return;
                if (values.GetValueOrDefault("auto_size_in") is "1" or "true" or "True")
                {
                    var extent = document.TitleExtent(node.Id, document.KeyframeTime(sequence.Id, view.Clip, time, true));
                    values["size_in"] = FormattableString.Invariant($"{extent.Width} {extent.Height}");
                }
            }
            // Only the first active transform sees a native still. Later
            // transforms operate on its already rasterized sequence frame.
            var source = kind == "transform" && !view.Chain.TakeWhile(id => id != node.Id)
                .Any(id => view.Nodes.Any(n => n.Id == id && n.Type == BuiltIn + "transform" && n.Enabled))
                ? document.StillExtent(view.Clip) : null;
            sequenceViewer.BeginHandles(sequence, node.Id, kind, source, values, () => SuppressEffectOverlay(false),
                values => Try(() => ChangeVideoEffect(() => document.ApplyHandleEdit(view, node.Id,
                    Labels.EffectName(node.Type, node.Label), values))));
            return;
        }
        var overlay = document.OpenOverlay(view, node.Id);
        if (overlay == null)
        {
            if (manual) status.Text = Labels.NoOverlay;
            return;
        }
        if (manual) status.Text = Labels.OverlayHelp;
        sequenceViewer.BeginOverlay(overlay, sequence, () => SuppressEffectOverlay(manual), () => Try(() =>
        {
            RefreshGraph(keepOverlay: true);
            undoItem.IsEnabled = undo.IsEnabled = CanUndo;
            redoItem.IsEnabled = redo.IsEnabled = CanRedo;
            UpdateHistory();
        }), node.Id);
    }

    /// <summary>Request the CPU image needed by the overlay.</summary>
    private void RequestEffectOverlayFrame()
    {
        if (transport.Active != null || !sequenceViewer.Pending.IsCompleted ||
            !sequenceViewer.OverlayFrameMissing || effectOverlayRedrawTag == sequenceViewer.RequestedTag) return;
        sequenceViewer.Redraw();
        effectOverlayRedrawTag = sequenceViewer.RequestedTag;
    }
}
