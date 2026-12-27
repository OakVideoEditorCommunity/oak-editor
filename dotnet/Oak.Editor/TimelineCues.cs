using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Quercus;

internal sealed partial class TimelineView
{
    internal event Action<ulong, Captions, Func<Captions, Captions>>? EditCues;
    internal Action<int>? CaptionTarget;
    internal Func<Guid, ContextMenu>? CueMenu;
    private readonly HashSet<Guid> selectedCues = [];
    internal IReadOnlySet<Guid> SelectedCues => selectedCues;
    internal Guid? SelectedCue => selectedCues.Count == 1 && selectedClips.Count == 0 ? selectedCues.Single() : null;
    private readonly Dictionary<Guid, (Button Button, int Track)> cueButtons = [];
    private sealed record CueDrag(IPointer Pointer, Point Origin, CaptionCue Cue, int Track, bool? Head, Border Ghost);
    private CueDrag? cueDrag;

    /// <summary>Paint cue selection state.</summary>
    private static void PaintCue(Button button, bool selected)
    {
        button.BorderBrush = selected ? Brushes.White : Brushes.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = button.BorderBrush;
        button.Resources["ButtonBorderBrushPressed"] = button.BorderBrush;
    }

    /// <summary>Remove cues from the current selection.</summary>
    private void ClearCueSelection()
    {
        foreach (var id in selectedCues)
            if (cueButtons.TryGetValue(id, out var entry)) PaintCue(entry.Button, false);
        selectedCues.Clear();
    }

    /// <summary>Check whether the subtitle lane participates in targeted edits.</summary>
    private bool CueTargeted(int index) => snapshot.Any(t => t.Media == TrackMedia.Subtitle && t.Index == index && targets.Contains(t.Id));

    /// <summary>Read the lock for the cue's track.</summary>
    private bool CueLocked(int index) => captions == null || captions.Tracks[index].Locked ||
        !snapshot.Any(t => t.Media == TrackMedia.Subtitle && t.Index == index && !t.Locked);

    /// <summary>Install cue selection, trim and drag handlers.</summary>
    private void WireCue(Button button, CaptionCue cue, int track)
    {
        cueButtons.Add(cue.Id, (button, track));
        button.BorderThickness = new Thickness(2);
        PaintCue(button, selectedCues.Contains(cue.Id));
        // Apply pointer modifiers to cue selection.
        void Select()
        {
            Focus();
            SelectClips(false);
            selectedCues.Add(cue.Id);
            if (snapshot.FirstOrDefault(item => item.Media == TrackMedia.Subtitle && item.Index == track) is { } lane)
                HighlightTrack(lane.Id);
            CaptionTarget?.Invoke(track);
            PaintCue(button, true);
        }
        // Distinguish head and tail trims from body drags.
        bool? Edge(double x)
        {
            double zone = Math.Min(9, button.Bounds.Width * .3);
            return x < zone ? true : x >= button.Bounds.Width - zone ? false : null;
        }
        button.Click += (_, _) => Select();
        button.ContextMenu = CueMenu?.Invoke(cue.Id);
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.IsRightButtonPressed && !selectedCues.Contains(cue.Id)) Select();
        }, RoutingStrategies.Tunnel);
        button.PointerMoved += (_, e) =>
            button.Cursor = !CueLocked(track) && Edge(e.GetPosition(button).X).HasValue ? trimCursor : null;
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (drag != null || cueDrag != null || !e.GetCurrentPoint(lanes).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != 0)
            {
                Focus();
                if (!CueLocked(track))
                {
                    BoxSelection.Update(selectedCues, [cue.Id], e.KeyModifiers);
                    Inspect?.Invoke(null);
                    PaintSelection();
                }
                return;
            }
            if (e.ClickCount == 1 && selectedCues.Contains(cue.Id) && selectedCues.Count + selectedClips.Count > 1 &&
                Edge(e.GetPosition(button).X) == null && current is ulong seq)
            {
                Focus();
                ClipMove? plan = null;
                try { if (selectedClips.Count > 0) plan = project.PlanMove(seq, selectedClips); }
                catch (Exception ex) when (ex is InvalidOperationException or OverflowException)
                {
                    MoveError?.Invoke(Labels.CannotMove);
                    return;
                }
                moved = false;
                transfer = null;
                previewDelta = null;
                e.Pointer.Capture(lanes);
                drag = new(e.Pointer, e.GetPosition(lanes), 0, plan, frame,
                    magnet.IsChecked == true ? (long)(7d * rate.Numerator / (pixelsPerSecond * rate.Denominator)) : 0,
                    null, null, null, false, CaptureCues(track));
                return;
            }
            Select();
            if (e.ClickCount == 2) { OpenCue?.Invoke(cue.Id); return; }
            if (CueLocked(track)) return;
            var ghost = new Border { Height = button.Height, BorderBrush = Brushes.White, BorderThickness = new Thickness(2), Opacity = .7 };
            cueDrag = new(e.Pointer, e.GetPosition(lanes), cue, track, Edge(e.GetPosition(button).X), ghost);
            e.Pointer.Capture(lanes);
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Discard the current cue preview.</summary>
    private bool CancelCueDrag()
    {
        if (cueDrag is not { } action) return false;
        cueDrag = null;
        preview.Children.Remove(action.Ghost);
        if (action.Pointer.Captured == lanes) action.Pointer.Capture(null);
        return true;
    }

    /// <summary>Install shared cue gesture handling.</summary>
    private void InitializeCueDrag()
    {
        lanes.PointerCaptureLost += (_, e) =>
        {
            if (cueDrag?.Pointer == e.Pointer) CancelCueDrag();
        };
        lanes.PointerMoved += (_, e) =>
        {
            if (cueDrag is not { } action || action.Pointer != e.Pointer) return;
            e.Handled = true;
            CuePlacement(action, e.GetPosition(lanes));
        };
        lanes.PointerReleased += (_, e) =>
        {
            if (cueDrag is not { } action || action.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            var target = CuePlacement(action, e.GetPosition(lanes));
            CancelCueDrag();
            if (target is not { } result || current is not ulong sequence || captions == null) return;
            if (result == (action.Track, action.Cue.Start, action.Cue.End)) return;
            EditCues?.Invoke(sequence, captions, before => before.OverwriteCue(action.Cue.Id, result.Track, result.Start, result.End));
        };
    }

    // Keep the pointer's original offset inside the cue. Track rows appear
    // in reverse subtitle order and are not interchangeable with track indices.
    /// <summary>Calculate the destination for a dragged cue.</summary>
    private (int Track, long Start, long End)? CuePlacement(CueDrag action, Point position)
    {
        double dx = position.X - action.Origin.X;
        var ghost = action.Ghost;
        if (Math.Abs(dx) < 3 && Math.Abs(position.Y - action.Origin.Y) < 3)
        {
            preview.Children.Remove(ghost);
            return null;
        }
        var cue = action.Cue;
        int row = (int)Math.Floor((position.Y - RulerHeight) / RowHeight);
        var target = action.Head.HasValue
            ? snapshot.Single(t => t.Media == TrackMedia.Subtitle && t.Index == action.Track)
            : TrackAt(position);
        bool valid = target is { Media: TrackMedia.Subtitle } && !CueLocked(target.Index);
        if (target != null) row = trackRows.IndexOf(target.Id);
        double unit = pixelsPerSecond * rate.Denominator / rate.Numerator;
        long delta = (long)Math.Round(dx / unit, MidpointRounding.AwayFromZero);
        if (valid && magnet.IsChecked == true)
        {
            double tolerance = 7 / unit;
            long shift = 0;
            // Evaluate a candidate snap against the gesture.
            void Snap(long edge, long mark)
            {
                long distance = mark - edge - delta;
                if (Math.Abs(distance) > tolerance) return;
                tolerance = Math.Abs(distance);
                shift = distance;
            }
            // Compare only the edges moved by this gesture.
            void Anchor(long mark)
            {
                if (action.Head != false) Snap(cue.Start, mark);
                if (action.Head != true) Snap(cue.End, mark);
            }
            Anchor(frame);
            foreach (var other in captions!.Tracks[target!.Index].Cues)
            {
                if (other.Id == cue.Id) continue;
                Anchor(other.Start);
                Anchor(other.End);
            }
            delta += shift;
        }
        long start = cue.Start, end = cue.End;
        // Cue ends are exclusive. Reserve one frame for a trim and translate both
        // ends together for a move so clamping at zero preserves the duration.
        if (action.Head == true) start = Math.Clamp(start + delta, 0, end - 1);
        else if (action.Head == false) end = Math.Max(start + 1, end + delta);
        else
        {
            long shift = Math.Max(-start, delta);
            start += shift;
            end += shift;
        }
        if (end > int.MaxValue) valid = false;
        if (!preview.Children.Contains(ghost)) preview.Children.Add(ghost);
        Canvas.SetTop(ghost, RulerHeight + row * RowHeight + 1);
        Canvas.SetLeft(ghost, start * unit);
        ghost.Width = Math.Max(1, (end - start) * unit - 1);
        ghost.Background = valid ? Brushes.DodgerBlue : Brushes.IndianRed;
        return valid ? (target!.Index, start, end) : null;
    }
}
