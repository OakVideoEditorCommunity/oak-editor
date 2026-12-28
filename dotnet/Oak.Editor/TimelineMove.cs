using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class TimelineView
{
    private readonly Cursor trimCursor = new(StandardCursorType.SizeWestEast);
    private readonly ToggleButton magnet = new() { Content = Labels.Snap, IsChecked = true };
    private readonly Canvas preview = new() { IsHitTestVisible = false };
    private readonly Dictionary<ulong, Button> clipButtons = [];
    private readonly HashSet<ulong> selectedClips = [];
    internal ulong? PrimaryClip { get; private set; }
    internal Func<ulong, ContextMenu>? ClipMenu;
    private sealed record Drag(IPointer Pointer, Point Origin, ulong Clip, ClipMove? Plan, long Anchor, long Tolerance, ClipTrim? Trim, string? Error, PrecisionTool? Tool, bool Head, CueGroup? Group = null);
    private Drag? drag;
    private bool moved;
    private long? previewDelta;
    private ClipMove.Transfer? transfer;
    private readonly List<ulong> trackRows = [];
    internal event Action<ulong?>? Inspect;
    internal event Func<ulong, bool>? ActivateClip;
    internal event Action<ulong, ulong[], Guid[], bool>? DeleteClips;
    internal event Action<ClipMove, long, ClipMove.Transfer?>? CommitMove;
    internal event Action<ClipTrim, long>? CommitTrim;
    internal event Action<string>? MoveError;
    internal int SelectedClipCount => selectedClips.Count;
    internal int PreviewCount => preview.Children.Count;

    /// <summary>Initialize shared clip gesture handling.</summary>
    private void InitializeDrag()
    {
        ToolTip.SetTip(magnet, Labels.SnapHint);
        AutomationProperties.SetName(magnet, Labels.SnapHint);
        lanes.PointerMoved += (_, e) =>
        {
            if (drag is not { } d || d.Pointer != e.Pointer) return;
            e.Handled = true;
            previewDelta = DrawMove(d, e.GetPosition(lanes));
        };
        lanes.PointerReleased += (_, e) =>
        {
            if (drag is not { } d || d.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            var delta = previewDelta;
            CancelDrag();
            if (!moved) return;
            if (delta == null) MoveError?.Invoke(d.Error ?? Labels.Occupied);
            else if (delta != 0 || transfer != null || d.Group != null && cueOffset != 0)
            {
                if (d.Tool is { } tool) CommitPrecision?.Invoke(d.Clip, tool, d.Head, delta.Value);
                else if (d.Trim is { } trim) CommitTrim?.Invoke(trim, trim.Original + delta.Value);
                else if (d.Group is { } group && current is ulong seq)
                {
                    if (d.Plan != null) MoveWithCaptions?.Invoke(d.Plan, delta.Value, transfer, group.Before, group.Ids.ToArray(), cueOffset);
                    else EditCues?.Invoke(seq, group.Before, before => before.MoveCues(group.Ids, delta.Value, cueOffset));
                }
                else if (d.Plan != null) CommitMove?.Invoke(d.Plan, delta.Value, transfer);
            }
        };
        lanes.PointerCaptureLost += (_, e) =>
        {
            if (drag?.Pointer == e.Pointer) CancelDrag();
        };
        DetachedFromVisualTree += (_, _) => CancelDrag();
    }

    /// <summary>Clear drag state and its visual preview.</summary>
    internal bool CancelDrag()
    {
        if (CancelCueDrag()) return true;
        if (drag is not { } d) return false;
        drag = null;
        preview.Children.Clear();
        if (d.Pointer.Captured == lanes) d.Pointer.Capture(null);
        return true;
    }

    /// <summary>Replace clip selection with the specified IDs.</summary>
    internal void SelectClips(bool all)
    {
        if (drag != null || cueDrag != null) return;
        ClearCueSelection();
        selectedClips.Clear();
        PrimaryClip = null;
        SelectedTransition = null;
        if (all)
        {
            selectedClips.UnionWith(snapshot.Where(t => targets.Contains(t.Id)).SelectMany(t => t.Blocks).Where(b => clipButtons.ContainsKey(b.Id)).Select(b => b.Id));
            selectedCues.UnionWith(cueButtons.Where(p => CueTargeted(p.Value.Track) && !CueLocked(p.Value.Track)).Select(p => p.Key));
        }
        Inspect?.Invoke(null);
        PaintSelection();
    }

    /// <summary>Hide in-flight drag selection from unrelated commands.</summary>
    internal ulong[] Selection() => drag == null ? selectedClips.ToArray() : [];

    /// <summary>Delete selected timeline items.</summary>
    internal void DeleteSelection(bool ripple = false)
    {
        if (current is not ulong seq || drag != null || cueDrag != null) return;
        if (SelectedTransition is ulong transition)
        {
            RemoveTransition?.Invoke(transition);
            return;
        }
        if (selectedCues.Any(id => !cueButtons.TryGetValue(id, out var item) || CueLocked(item.Track)))
        {
            MoveError?.Invoke(Labels.Translate("avalonia.DeleteLockedCaptions",
                Labels.Chinese ? "选区包含锁定字幕，请先解锁或取消选择。" : "The selection includes locked captions. Unlock or deselect them first."));
            return;
        }
        if (selectedClips.Count + selectedCues.Count != 0)
            DeleteClips?.Invoke(seq, selectedClips.ToArray(), selectedCues.ToArray(), ripple);
    }

    /// <summary>Refresh clip highlighting after selection changes.</summary>
    private void PaintSelection()
    {
        if (selectedClips.Count != 0 || selectedCues.Count != 0) SelectedTransition = null;
        foreach (var (id, button) in transitionButtons)
        {
            button.BorderBrush = SelectedTransition == id ? Brushes.White : Brushes.Transparent;
            button.Resources["ButtonBorderBrushPointerOver"] = button.BorderBrush;
        }
        foreach (var (id, entry) in cueButtons) PaintCue(entry.Button, selectedCues.Contains(id));
        if (PrimaryClip is { } primary && !selectedClips.Contains(primary)) PrimaryClip = null;
        if (SelectionTrack(snapshot, PrimaryClip) is ulong selected) HighlightTrack(selected);
        foreach (var (id, button) in clipButtons)
        {
            bool main = PrimaryClip == id;
            button.BorderThickness = main ? new Thickness(6, 3, 3, 3) : new Thickness(2);
            button.BorderBrush = selectedClips.Contains(id) ? Brushes.White : Brushes.Transparent;
            button.Resources["ButtonBorderBrushPointerOver"] = button.BorderBrush;
            button.Resources["ButtonBorderBrushPressed"] = button.BorderBrush;
            if (button.Content is TextBlock label) label.FontWeight = main ? FontWeight.Bold : FontWeight.Normal;
        }
        RefreshLinkMenu();
    }

    /// <summary>Track a menu item whose action depends on link state.</summary>
    internal void RegisterLinkItem(MenuItem item) => linkItems.Add(item);

    /// <summary>Offer link or unlink according to the current selection.</summary>
    internal void RefreshLinkMenu()
    {
        if (linkItems.Count == 0) return;
        var state = current is ulong seq && selectedClips.Count > 0
            ? project.ResolveClipLinks(seq, selectedClips)
            : new ClipLinkSelection(ClipLinkAction.Link, false, [], null);
        string label = state.Action == ClipLinkAction.Unlink ? Labels.Unlink : Labels.Link;
        foreach (var item in linkItems)
        {
            item.Header = label;
            item.IsEnabled = state.Enabled;
        }
    }

    /// <summary>Attach move and trim gestures to one clip.</summary>
    private void WireMove(ProjectDocument project, Button button, ulong id)
    {
        clipButtons[id] = button;
        button.ContextMenu = ClipMenu?.Invoke(id);
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (current is not ulong seq || !e.GetCurrentPoint(button).Properties.IsRightButtonPressed) return;
            try
            {
                var group = selectedClips.Contains(id) ? [id] : project.LinkedSelection(seq, [id]);
                if (!selectedClips.Contains(id)) { selectedClips.Clear(); ClearCueSelection(); }
                selectedClips.UnionWith(group);
                PrimaryClip = id;
                PaintSelection();
                Inspect?.Invoke(id);
            }
            catch (InvalidOperationException) { SelectClips(false); }
        }, RoutingStrategies.Tunnel);
        // Resolve which edge the pointer can trim.
        bool? Edge(double x)
        {
            double zone = Math.Min(9, button.Bounds.Width * .3);
            return x < zone ? true : x >= button.Bounds.Width - zone ? false : null;
        }
        button.PointerMoved += (_, e) =>
            button.Cursor = Edge(e.GetPosition(button).X).HasValue ? trimCursor : null;
        ToolTip.SetTip(button, $"{ToolTip.GetTip(button)}\n{Labels.TrimHint}");
        button.BorderThickness = new Thickness(2);
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (current is not ulong seq || drag != null || cueDrag != null || !e.GetCurrentPoint(lanes).Properties.IsLeftButtonPressed)
                return;
            bool additive = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != 0;

            if (!additive && e.ClickCount == 2 && ActivateClip?.Invoke(id) == true)
            {
                e.Handled = true;
                return;
            }
            var tool = additive ? null : Tool;
            bool nearerHead = e.GetPosition(button).X < button.Bounds.Width / 2;
            var edge = tool is PrecisionTool.Roll or PrecisionTool.Ripple ? nearerHead :
                additive || tool != null ? null : Edge(e.GetPosition(button).X);
            try
            {
                ulong[] group;
                try { group = !additive && !edge.HasValue && tool == null && selectedClips.Contains(id) ? [id] : project.LinkedSelection(seq, [id]); }
                catch (InvalidOperationException) when (snapshot.Any(t => !t.Locked && t.Blocks.Any(b => b.Id == id)))
                {
                    // A locked follower prevents movement, but the unlocked clip can still be inspected or muted.
                    group = [id];
                }
                if (additive && selectedClips.Contains(id))
                {
                    selectedClips.ExceptWith(group);
                    Inspect?.Invoke(null);
                    PaintSelection();
                    e.Handled = true;
                    return;
                }
                if (tool != null || edge.HasValue || (!additive && !selectedClips.Contains(id)))
                {
                    selectedClips.Clear();
                    ClearCueSelection();
                }
                selectedClips.UnionWith(group);
                PrimaryClip = id;
                PaintSelection();
                e.Handled = true;
                Inspect?.Invoke(id);
                button.Focus();
                // Moving preserves sub-frame timing. Trimming has its own source bounds.
                ClipTrim? trim = null;
                ClipMove? plan = null;
                string? errorHint = null;
                try
                {
                    trim = tool == null && edge is bool head ? project.PlanTrim(seq, id, head) : null;
                    plan = trim?.Group ?? project.PlanMove(seq, selectedClips);
                }
                catch (Exception error) when (error is InvalidOperationException or OverflowException)
                {
                    errorHint = edge.HasValue ? Labels.CannotTrim : Labels.CannotMove;
                }
                moved = false;
                transfer = null;
                previewDelta = null;
                e.Pointer.Capture(lanes);
                drag = new(e.Pointer, e.GetPosition(lanes), id, plan, frame,
                    magnet.IsChecked == true ? (long)(7d * rate.Numerator / (pixelsPerSecond * rate.Denominator)) : 0, trim, errorHint, tool, nearerHead, edge.HasValue ? null : CaptureCues(null));
            }
            catch (Exception error) when (error is InvalidOperationException or OverflowException)
            {
                selectedClips.Clear();
                Inspect?.Invoke(null);
                PaintSelection();
                MoveError?.Invoke(edge.HasValue ? Labels.CannotTrim : Labels.CannotMove);
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Preview the proposed placement before committing.</summary>
    private long? DrawMove(Drag d, Point point)
    {
        double dx = point.X - d.Origin.X;
        if (!moved && Math.Abs(dx) < 3 && Math.Abs(point.Y - d.Origin.Y) < 3) return 0;
        moved = true;
        if (d.Group != null) return DrawGroup(d, d.Group, point, dx);
        if (d.Plan == null) return null;
        var leader = d.Plan.Moving.Single(b => b.Id == d.Clip);
        int source = trackRows.IndexOf(leader.Track);
        int row = d.Tool != null || d.Trim != null ? source : (int)Math.Floor((point.Y - RulerHeight) / RowHeight);
        transfer = row != source && row >= 0 && row < trackRows.Count ? new(d.Clip, trackRows[row]) : null;
        // A vertical excursion outside compatible lanes should not cancel a horizontal drag.
        if (transfer is { } candidate && snapshot.FirstOrDefault(t => t.Id == candidate.Track)?.Media !=
            snapshot.First(t => t.Id == leader.Track).Media) transfer = null;
        double unit = pixelsPerSecond * rate.Denominator / rate.Numerator;
        long requested = (long)Math.Round(dx / unit, MidpointRounding.AwayFromZero);
        long? delta = d.Tool != null ? requested : d.Trim is { } trim
            ? trim.Preview((long)Int128.Clamp((Int128)trim.Original + requested, 0, long.MaxValue),
                d.Anchor, d.Tolerance) - trim.Original
            : d.Plan.Preview(requested, d.Anchor, d.Tolerance, transfer);
        if (preview.Children.Count == 0)
            foreach (var block in d.Plan.Moving)
            {
                var button = clipButtons[block.Id];
                var ghost = new Border
                {
                    Width = button.Width, Height = button.Height, Opacity = .65,
                    BorderThickness = new Thickness(2), BorderBrush = Brushes.White
                };
                Canvas.SetTop(ghost, Canvas.GetTop(button));
                preview.Children.Add(ghost);
            }
        var mapping = transfer is { } target ? d.Plan.Destinations(target) : null;
        for (int i = 0; i < d.Plan.Moving.Count; i++)
        {
            var button = clipButtons[d.Plan.Moving[i].Id];
            var ghost = (Border)preview.Children[i];
            Canvas.SetTop(ghost, Canvas.GetTop(button) + (mapping?.ContainsKey(d.Plan.Moving[i].Track) == true ? (row - source) * RowHeight : 0));
            ghost.Background = delta.HasValue ? Brushes.DodgerBlue : Brushes.IndianRed;
            double shift = (delta ?? requested) * unit;
            bool? head = d.Tool is PrecisionTool.Roll or PrecisionTool.Ripple ? d.Head : d.Trim?.Head;
            if (head != null) ghost.Width = Math.Max(1, button.Width + (head.Value ? -shift : shift));
            Canvas.SetLeft(ghost, Canvas.GetLeft(button) + (head == false || d.Tool == PrecisionTool.Slip ? 0 : shift));
        }
        return delta;
    }
}
