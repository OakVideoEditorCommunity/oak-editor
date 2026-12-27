using Avalonia;
using Oak.Application;
using Avalonia.Controls;
using Avalonia.Input;
using Quercus;

internal sealed partial class TimelineView
{
    internal static readonly (Key Key, string Label, PrecisionTool? Tool)[] Tools =
    [
        (Key.V, Labels.Translate("menu.tools.pointer", "Pointer"), null),
        (Key.X, Labels.Translate("menu.tools.edit", "Edit"), null),
        (Key.A, Labels.Translate("menu.tools.add", "Add"), null),
        (Key.R, Labels.Translate("menu.tools.record", "Record"), null),
        (Key.D, Labels.Translate("menu.tools.track_select", "Track select"), null),
        (Key.C, Labels.Translate("menu.tools.razor_tool", "Razor"), null),
        (Key.Z, Labels.Translate("menu.tools.zoom_tool", "Zoom"), null),
        (Key.H, Labels.Translate("menu.tools.hand", "Hand"), null),
        (Key.T, Labels.Translate("menu.tools.transition", "Transition"), null),
        (Key.B, Labels.Translate("menu.tools.ripple", "Ripple"), PrecisionTool.Ripple),
        (Key.N, Labels.Translate("menu.tools.rolling", "Roll"), PrecisionTool.Roll),
        (Key.Y, Labels.Translate("menu.tools.slip", "Slip"), PrecisionTool.Slip),
        (Key.U, Labels.Translate("menu.tools.slide", "Slide"), PrecisionTool.Slide)
    ];
    private readonly ComboBox toolPicker = new()
    {
        ItemsSource = Tools.Select(t => $"{t.Label} ({t.Key})").ToArray(), SelectedIndex = 0, MinWidth = 98
    };
    internal PrecisionTool? Tool => toolPicker.SelectedIndex > 0 ? Tools[toolPicker.SelectedIndex].Tool : null;
    internal event Action<ulong, PrecisionTool, bool, long>? CommitPrecision;

    internal Key ToolKey => Tools[Math.Max(0, toolPicker.SelectedIndex)].Key;
    internal Action<IReadOnlySet<ulong>, long>? Razor;
    internal Action<ulong, bool>? Transition;
    internal Action<ulong, long>? AddAt, RecordAt;

    // Hit-test the lanes before the individual clip captures a move gesture.
    /// <summary>Install pointer handling for precision edit tools.</summary>
    private void InitializeTools()
    {
        IPointer? pan = null;
        Point origin = default;
        Vector offset = default;
        lanes.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (current == null || !e.GetCurrentPoint(lanes).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(lanes);
            if (point.Y < scroll.Offset.Y + RulerHeight) return;
            if (ToolKey == Key.H)
            {
                pan = e.Pointer;
                origin = e.GetPosition(scroll);
                offset = scroll.Offset;
                pan.Capture(lanes);
                e.Handled = true;
                return;
            }
            e.Handled = ApplyTool(point, (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        lanes.PointerMoved += (_, e) =>
        {
            if (pan != e.Pointer) return;
            scroll.Offset = offset + (Vector)(origin - e.GetPosition(scroll));
            e.Handled = true;
        };
        lanes.PointerReleased += (_, e) =>
        {
            if (pan != e.Pointer) return;
            pan = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        lanes.PointerCaptureLost += (_, e) => { if (e.Pointer == pan) pan = null; };
    }

    /// <summary>Dispatch the active tool at the interaction point.</summary>
    internal bool ApplyTool(Point point, bool secondary)
    {
        if (ToolKey == Key.Z)
        {
            Zoom(secondary ? .8 : 1.25, point.X - scroll.Offset.X);
            return true;
        }
        if (ToolKey is not (Key.D or Key.C or Key.T or Key.X or Key.A or Key.R) || current == null) return false;
        var track = TrackAt(point);
        if (track == null || track.Locked || track.Media == TrackMedia.Subtitle) return true;
        long at = FrameAt(point.X);
        if (ToolKey is Key.A or Key.R)
        {
            if (ToolKey == Key.A && track.Media == TrackMedia.Video) AddAt?.Invoke(track.Id, at);
            if (ToolKey == Key.R && track.Media == TrackMedia.Audio) RecordAt?.Invoke(track.Id, at);
            return true;
        }
        var hits = track.Blocks.Where(b => b.IsClip && (secondary && ToolKey == Key.D ||
            FrameTime.Count(b.End, rate) > at)).ToArray();
        if (ToolKey == Key.D)
        {
            SelectClips(false);
            selectedClips.UnionWith(hits.Select(b => b.Id));
            PaintSelection();
            return true;
        }
        var clip = hits.FirstOrDefault(b => FrameTime.Count(b.Start, rate) <= at);
        if (clip == null) return true;
        if (ToolKey == Key.X)
        {
            SelectClips(false);
            try { selectedClips.UnionWith(project.LinkedSelection(current.Value, [clip.Id])); }
            catch (InvalidOperationException ex) { MoveError?.Invoke(ex.Message); return true; }
            PrimaryClip = clip.Id;
            PaintSelection();
            Inspect?.Invoke(clip.Id);
            ActivateClip?.Invoke(clip.Id);
            return true;
        }
        if (ToolKey == Key.T) Transition?.Invoke(clip.Id, point.X < (X(clip.Start) + X(clip.End)) / 2);
        else if (FrameTime.Count(clip.Start, rate) < at) Razor?.Invoke(new HashSet<ulong> { track.Id }, at);
        return true;
    }

    /// <summary>Update the current tool and its visual selection.</summary>
    internal bool SelectTool(Key key)
    {
        int index = Array.FindIndex(Tools, t => t.Key == key);
        if (index < 0) return false;
        CancelDrag();
        toolPicker.SelectedIndex = index;
        Focus();
        return true;
    }
}

internal sealed partial class Workspace
{
    /// <summary>Run the precision command at the current playhead.</summary>
    private void PrecisionAtPlayhead(bool head, bool roll)
    {
        var ids = timeline.Selection();
        if (ids.Length == 0) throw new InvalidOperationException(Labels.Select);
        Change(() => document.PrecisionAt(ActiveSequence.Id, ids, roll, head, sequenceViewer.Position));
    }

    // Keep text input and viewer transport shortcuts independent of the active tool.
    /// <summary>Resolve keys scoped to timeline editing.</summary>
    private bool TimelineKey(Key key, KeyModifiers mods)
    {
        if (mods == KeyModifiers.None && timeline.SelectTool(key)) return true;
        if (mods == KeyModifiers.None && key == Key.S) { timeline.ToggleSnap(); return true; }
        if (!timeline.IsKeyboardFocusWithin) return false;
        const KeyModifiers ctrl = KeyModifiers.Control;
        Action? run = (mods, key) switch
        {
            (KeyModifiers.None, Key.Q or Key.W) => () => PrecisionAtPlayhead(key == Key.Q, false),
            (ctrl | KeyModifiers.Shift, Key.W) => () => _ = SynchronizeSelection(SyncMethod.Waveform),
            (ctrl | KeyModifiers.Alt, Key.Q or Key.W) => () => PrecisionAtPlayhead(key == Key.Q, true),
            (KeyModifiers.None, Key.OemComma or Key.OemPeriod) => () => EditSource(key == Key.OemComma),
            (KeyModifiers.None, Key.G) => () => MarkRange(null),
            (KeyModifiers.None, Key.OemSemicolon or Key.OemQuotes) => () => UseRange(key == Key.OemSemicolon, true),
            (KeyModifiers.None or KeyModifiers.Shift, Key.OemPlus or Key.Add) => () => timeline.Zoom(2),
            (KeyModifiers.None, Key.OemMinus or Key.Subtract) => () => timeline.Zoom(.5),
            (ctrl, Key.OemPlus or Key.Add) => () => timeline.ResizeTracks(18),
            (ctrl, Key.OemMinus or Key.Subtract) => () => timeline.ResizeTracks(-18),
            _ => null
        };
        if (run == null) return false;
        Try(run);
        return true;
    }
}
