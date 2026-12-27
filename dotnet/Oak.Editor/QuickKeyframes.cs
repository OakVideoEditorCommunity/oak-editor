using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Quercus;

internal sealed partial class Workspace
{
    private static string QuickKeyLabel => Labels.Translate("menu.edit.quick_keyframe",
        Local("在播放头处添加或更新关键帧", "Add or update keyframe at playhead"));
    private sealed record KeyField(ulong Clip, ulong Node, string Input, string Label, Control Row, bool Media);
    private sealed record QuickTarget(KeyField Field, Action Write, bool Locked);
    private readonly List<QuickTarget> quickTargets = [];
    // Keep only the address across inspector rebuilds, never an old graph or editor delegate.
    private (ulong Sequence, ulong Clip, ulong Node, string Input)? lastKeyField;

    /// <summary>Register a keyframe action scoped to a clip and field.</summary>
    private Button RegisterKeyField(KeyField field, bool locked, IReadOnlyList<EffectKey> keys,
        Action<Rational, CurveMode> set)
    {
        var address = (Sequence: ActiveSequence.Id, field.Clip, field.Node, field.Input);
        // Remember the field targeted by the next shortcut.
        void Remember() => lastKeyField = address;
        // Check selection and lock state again before writing a key.
        void Write()
        {
            if (locked || selected is not { } seq || seq.Id != address.Sequence || inspectedClip != field.Clip ||
                !quickTargets.Any(t => ReferenceEquals(t.Field, field))) return;
            var at = SequenceTime(seq, sequenceViewer.Position);
            Rational time;
            try { time = document.KeyframeTime(seq.Id, field.Clip, at, field.Media); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                status.Text = Labels.Translate("avalonia.KeyOutsideClip", Local("请将播放头移到选中的未锁定片段内。", "Move the playhead inside the selected unlocked clip."));
                return;
            }
            Remember();
            // Replacing a key keeps its interpolation and the SDK preserves its handles.
            var previous = keys.FirstOrDefault(k => (Int128)k.Time.Numerator * time.Denominator ==
                (Int128)time.Numerator * k.Time.Denominator);
            set(time, previous?.Mode ?? CurveMode.Linear);
        }
        quickTargets.Add(new(field, Write, locked));
        field.Row.AddHandler(InputElement.PointerPressedEvent, (_, _) => Remember(), RoutingStrategies.Tunnel, true);
        field.Row.AddHandler(InputElement.GotFocusEvent, (_, _) => Remember(), RoutingStrategies.Bubble, true);
        var item = Item(QuickKeyLabel, Write);
        item.InputGesture = DisplayGesture(new KeyGesture(Key.K, KeyModifiers.Alt));
        item.IsEnabled = !locked;
        field.Row.ContextMenu = new ContextMenu { Items = { item } };
        var button = ActionButton("◆ " + Labels.Translate("avalonia.QuickKey", Local("添加关键帧", "Add key")), Write, QuickKeyLabel);
        button.Tag = "quick-key";
        if (item.InputGesture is { } shortcut) ToolTip.SetTip(button, $"{QuickKeyLabel}  ({shortcut})");
        button.IsEnabled = !locked;
        button.Focusable = false;
        button.Padding = new Thickness(6, 2);
        AutomationProperties.SetName(button, QuickKeyLabel + " · " + field.Label);
        return button;
    }

    /// <summary>Expose keyframe actions in the context menu.</summary>
    private IEnumerable<MenuItem> KeyframeItems()
    {
        foreach (var target in quickTargets)
        {
            var item = Item(target.Field.Label, target.Write);
            item.IsEnabled = !target.Locked;
            yield return item;
        }
    }

    /// <summary>Apply the shortcut to the last eligible field.</summary>
    private void QuickKeyframe()
    {
        var candidates = quickTargets.Where(t => !t.Locked && t.Field.Clip == inspectedClip).ToArray();
        if (candidates.Length == 0)
        {
            status.Text = Labels.Translate("avalonia.KeySelectClip", Local("请选择带有可动画参数的未锁定片段。", "Select an unlocked clip with animatable parameters."));
            return;
        }
        var target = candidates.FirstOrDefault(t => t.Field.Row.IsKeyboardFocusWithin)
            ?? candidates.FirstOrDefault(t => t.Field.Row.IsPointerOver)
            ?? candidates.FirstOrDefault(t => lastKeyField == (ActiveSequence.Id, t.Field.Clip, t.Field.Node, t.Field.Input)
                && (!t.Field.Media || selectedEffect == null || t.Field.Node == selectedEffect));
        if (target == null && candidates.Length == 1) target = candidates[0];
        if (target != null) { target.Write(); return; }

        // Never guess which parameter to key when several are available.
        var chooser = new ContextMenu();
        foreach (var item in KeyframeItems()) chooser.Items.Add(item);
        chooser.Open(timeline);
    }
}
