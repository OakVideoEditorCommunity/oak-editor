using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class Workspace
{
    // Exercise actual pointer routing and the document undo boundary, not just
    // the immutable caption operation. The two test tracks overlap in time.
    /// <summary>Exercise selection and trimming of subtitle cues.</summary>
    private void VerifyCueTimeline(ulong sequence, CaptionCue original)
    {
        using var mouse = new Pointer(73, PointerType.Mouse, true);
        var lanes = timeline.DropSurface;
        var before = document.ReadCaptions(sequence);
        long position = EditHistory.Position;
        long head = sequenceViewer.Position;
        // Find the timeline control for a cue.
        Button Find(string text)
        {
            UpdateLayout();
            return lanes.Children.OfType<Button>().Single(b => b.Content is TextBlock t && t.Text == text);
        }
        // Reverse the last edit before testing another gesture.
        void UndoEdit()
        {
            if (EditHistory.Position != position + 1) throw new Exception($"Expected one subtitle edit: {status.Text}");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var tracks = document.ReadCaptions(sequence).Tracks;
            for (int i = 0; i < tracks.Count; i++)
                if (!tracks[i].Cues.SequenceEqual(before.Tracks[i].Cues)) throw new Exception("Subtitle undo lost fragments");
        }
        // Simulate a cue pointer gesture.
        void Gesture(bool? headEdge, int frames, bool transfer = false, int clicks = 1)
        {
            var button = Find(original.Text);
            double x = headEdge switch { true => 2, false => button.Width - 2, _ => button.Width / 2 };
            double dy = transfer ? Canvas.GetTop(Find(before.Tracks[1].Cues.Single().Text)) - Canvas.GetTop(button) : 0;
            double unit = (button.Width + 1) / (original.End - original.Start);
            var start = button.TranslatePoint(new Point(x, 15), this)!.Value;
            var end = start + new Vector(unit * frames, dy);
            button.RaiseEvent(new PointerPressedEventArgs(button, mouse, this, start, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clicks));
            if (clicks == 2) return;
            if (mouse.Captured != lanes || timeline.SelectedCue != original.Id || timeline.SelectedClipCount != 0)
                throw new Exception("Cue pointer capture or selection");
            lanes.RaiseEvent(new PointerEventArgs(PointerMovedEvent, lanes, mouse, this, end, 1,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            if (timeline.PreviewCount != (frames == 0 ? 0 : 1) || EditHistory.Position != position)
                throw new Exception("Cue preview changed the project");
            lanes.RaiseEvent(new PointerReleasedEventArgs(lanes, mouse, this, end, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            if (timeline.PreviewCount != 0 || sequenceViewer.Position != head) throw new Exception("Cue gesture moved playhead");
        }

        // Activate a subtitle track switch.
        void ToggleHeader(string key)
        {
            UpdateLayout();
            var toggle = timeline.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Single(b => Equals(b.Content, key) && Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("S1 ·") == true);
            toggle.IsChecked = !toggle.IsChecked;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        ToggleHeader("S1");
        timeline.Focus();
        SendKey(timeline, Key.A);
        if (timeline.SelectedCues.Contains(original.Id) || timeline.SelectedCues.Count != 1)
            throw new Exception("Ctrl+A ignored the subtitle target");
        sequenceViewer.Seek(0);
        SendKey(timeline, Key.A, KeyModifiers.Shift);
        if (timeline.SelectedCues.Count != 1 || timeline.SelectedCues.Contains(original.Id))
            throw new Exception("Select later ignored the subtitle target");
        ToggleHeader("S1");
        timeline.Focus();
        sequenceViewer.Seek(original.Start + 1);
        SendKey(timeline, Key.B, KeyModifiers.Shift);
        if (!timeline.SelectedCues.Contains(original.Id)) throw new Exception("Select earlier missed cue");
        SendKey(timeline, Key.K);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Count != 2) throw new Exception($"Subtitle split: {status.Text}");
        UndoEdit();
        sequenceViewer.Seek(head);
        ToggleHeader("V");
        if (document.ReadCaptions(sequence).Tracks[0].Visible) throw new Exception("Hide subtitle track");
        UndoEdit();
        ToggleHeader("L");
        timeline.Focus();
        SendKey(timeline, Key.A);
        if (timeline.SelectedCues.Count != 1 || timeline.SelectedCues.Contains(original.Id))
            throw new Exception("Select all included a locked subtitle");
        UndoEdit();
        timeline.Focus();
        SendKey(timeline, Key.A);
        if (timeline.SelectedCues.Count != 2) throw new Exception("Select all omitted subtitle tracks");
        SendKey(timeline, Key.A, KeyModifiers.Control | KeyModifiers.Shift);
        if (timeline.SelectedCues.Count != 0) throw new Exception("Deselect left cues selected");
        var first = Find(original.Text);
        var second = Find(before.Tracks[1].Cues.Single().Text);
        var startBox = lanes.TranslatePoint(new Point(0, Canvas.GetTop(second) + 4), this)!.Value;
        var endBox = first.TranslatePoint(new Point(first.Width, 20), this)!.Value;
        lanes.RaiseEvent(new PointerPressedEventArgs(lanes, mouse, this, startBox, 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
        lanes.RaiseEvent(new PointerReleasedEventArgs(lanes, mouse, this, endBox, 1,
            new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        if (timeline.SelectedCues.Count != 2) throw new Exception("Box missed subtitle tracks");
        // Extend selection by clicking another cue.
        void AddClick(KeyModifiers modifier) => second.RaiseEvent(new PointerPressedEventArgs(second, mouse, this,
            second.TranslatePoint(new Point(5, 10), this)!.Value, 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), modifier, 1));
        AddClick(KeyModifiers.Control);
        if (timeline.SelectedCue != original.Id) throw new Exception("Toggle cue off");
        AddClick(KeyModifiers.Shift);
        if (timeline.SelectedCues.Count != 2) throw new Exception("Add cue selection");
        SendKey(timeline, Key.C);
        sequenceViewer.Seek(120);
        SendKey(timeline, Key.V);
        var pasted = document.ReadCaptions(sequence);
        if (pasted.Tracks.Any(t => t.Cues.Count != 2) ||
            pasted.Tracks[0].Cues[1].Start - pasted.Tracks[1].Cues[1].Start != original.Start - before.Tracks[1].Cues[0].Start)
            throw new Exception($"Multi-track paste changed relative timing: {status.Text}");
        UndoEdit();
        sequenceViewer.Seek(head);
        timeline.Focus();
        SendKey(timeline, Key.A);
        SendKey(timeline, Key.Delete, KeyModifiers.None);
        if (document.ReadCaptions(sequence).Tracks.Any(t => t.Cues.Count > 0)) throw new Exception("Multi-delete");
        UndoEdit();
        Change(() => document.PlaceTitle(sequence, null, 0, 30, "Mixed selection"));
        timeline.Focus();
        SendKey(timeline, Key.A);
        if (timeline.SelectedClipCount != 1 || timeline.SelectedCues.Count != 2) throw new Exception("Mixed selection");
        Change(() => document.AddTrack(sequence, TrackMedia.Video));
        var sourceTrack = document.Tracks(sequence).Single(t => t.Blocks.Any(b => b.IsClip));
        var destination = document.Tracks(sequence).First(t => t.Media == TrackMedia.Video && t.Id != sourceTrack.Id);
        foreach (string leader in new[] { original.Text, "Mixed selection" })
        {
            UpdateLayout();
            timeline.SelectClips(true);
            var button = leader == original.Text ? Find(leader) : lanes.Children.OfType<Button>().Single(timeline.IsClipButton);
            var origin = button.TranslatePoint(new Point(button.Width / 2, 14), this)!.Value;
            double dy = leader == original.Text ? 0 : (sourceTrack.Index - destination.Index) * (button.Height + 2);
            var end = origin + new Vector(96, dy);
            button.RaiseEvent(new PointerPressedEventArgs(button, mouse, this, origin, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            lanes.RaiseEvent(new PointerEventArgs(PointerMovedEvent, lanes, mouse, this, end, 1,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            if (timeline.PreviewCount != 3) throw new Exception($"Incomplete mixed drag preview from {leader}: {timeline.PreviewCount}");
            lanes.RaiseEvent(new PointerReleasedEventArgs(lanes, mouse, this, end, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            var title = document.Tracks(sequence).SelectMany(t => t.Blocks).Single(b => b.IsClip);
            long shift = Oak.Application.FrameTime.Count(title.Start, ActiveSequence.FrameRate);
            var actual = document.ReadCaptions(sequence);
            var expectedLane = leader == original.Text ? sourceTrack.Id : destination.Id;
            if (document.Tracks(sequence).Single(t => t.Blocks.Any(b => b.IsClip)).Id != expectedLane ||
                shift <= 0 || EditHistory.Position != position + 3 ||
                actual.Tracks.Where((t, i) => t.Cues.Single().Start != before.Tracks[i].Cues.Single().Start + shift).Any())
                throw new Exception($"Mixed move from {leader}: {shift}, {status.Text}");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!before.ContentEquals(document.ReadCaptions(sequence))) throw new Exception("Mixed move undo");
        }
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        timeline.Focus();
        SendKey(timeline, Key.A);
        // A generated title and its selected captions share one cut and undo.
        SendKey(timeline, Key.X);
        if (EditHistory.Position != position + 2 || document.ReadCaptions(sequence).Tracks.Any(t => t.Cues.Count > 0)
            || document.Tracks(sequence).Any(t => t.Blocks.Any(b => b.IsClip)))
            throw new Exception($"Mixed cut was not atomic: {status.Text}");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!before.ContentEquals(document.ReadCaptions(sequence)) ||
            document.Tracks(sequence).SelectMany(t => t.Blocks).Count(b => b.IsClip) != 1)
            throw new Exception("Mixed cut undo lost title or cues");
        timeline.Focus();
        SendKey(timeline, Key.A);
        SendKey(timeline, Key.Delete, KeyModifiers.None);
        if (EditHistory.Position != position + 2 || document.ReadCaptions(sequence).Tracks.Any(t => t.Cues.Count > 0)
            || document.Tracks(sequence).Any(t => t.Blocks.Any(b => b.IsClip)))
            throw new Exception($"Mixed delete was not atomic: {status.Text}");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!before.ContentEquals(document.ReadCaptions(sequence)) || !document.Tracks(sequence).Any(t => t.Blocks.Any(b => b.IsClip)))
            throw new Exception("Mixed undo did not restore both kinds of clips");
        timeline.SelectClips(true);
        var beforeLockedDelete = document.ReadCaptions(sequence);
        Change(() => document.ReplaceCaptions(sequence, beforeLockedDelete,
            beforeLockedDelete.Configure(0, beforeLockedDelete.Tracks[0].Visible, true, beforeLockedDelete.Tracks[0].Anchor)));
        long lockedDeleteHistory = EditHistory.Position;
        string? beforeLockedFeedback = status.Text;
        timeline.Focus();
        SendKey(timeline, Key.Delete, KeyModifiers.None);
        if (timeline.SelectedClipCount != 1 || timeline.SelectedCues.Count != 2 ||
            EditHistory.Position != lockedDeleteHistory || status.Text == beforeLockedFeedback ||
            !document.ReadCaptions(sequence).Tracks[0].Locked ||
            !document.Tracks(sequence).Any(t => t.Blocks.Any(b => b.IsClip)))
            throw new Exception("Locked mixed delete feedback or atomicity");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UndoEdit();
        timeline.SelectClips(false);
        sequenceViewer.Seek(head);

        Gesture(null, 0);
        if (originalCue != null || EditHistory.Position != position) throw new Exception("Single click opened cue editor");
        SendKey(timeline, Key.C);
        captionTrack.SelectedIndex = 1;
        UpdateLayout();
        if (captionRows.Children.Count(t => t.IsVisible) != 1 || !captionRows.Children[1].IsVisible)
            throw new Exception("Track dropdown did not select exactly one track");
        sequenceViewer.Seek(head + 1);
        SendKey(timeline, Key.V, KeyModifiers.Control | KeyModifiers.Alt);
        if (!document.ReadCaptions(sequence).Tracks[1].Cues.Any(c => c.Text == original.Text && c.Start == original.Start))
            throw new Exception("Caption paste at original time");
        UndoEdit();
        sequenceViewer.Seek(head);
        timeline.Focus();
        SendKey(timeline, Key.V);
        var copied = document.ReadCaptions(sequence);
        var copy = copied.Tracks[1].Cues.Single(c => c.Text == original.Text);
        if (copy.Id == original.Id || copy.Start != head || copy.End - copy.Start != original.End - original.Start ||
            copied.Tracks[0].Cues.Single() != original) throw new Exception("Caption clipboard changed source or timing");
        UndoEdit();
        Gesture(null, 0);
        SendKey(timeline, Key.X);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Count != 0) throw new Exception("Cut did not lift cue");
        UndoEdit();
        Gesture(null, 0);
        SendKey(timeline, Key.Enter, KeyModifiers.None);
        UpdateLayout();
        if (originalCue?.Id != original.Id || captionInput.IsVisible || captionSubmit != captionUpdateButton)
            throw new Exception("Caption edit shortcut or mode");
        captionTrack.SelectedIndex = 1;
        cueText.Text = "Updated";
        SendKey(cueText, Key.Enter);
        var revised = document.ReadCaptions(sequence);
        if (revised.Tracks[0].Cues.Count != 0 || !revised.Tracks[1].Cues.Any(c => c.Id == original.Id && c.Text == "Updated"))
            throw new Exception($"Update and move failed: {status.Text}");
        UndoEdit();
        sequenceViewer.Seek(head);
        Gesture(true, 4);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Single() != (original with { Start = original.Start + 4 }))
            throw new Exception("Subtitle trim start");
        UndoEdit();
        Gesture(false, -4);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Single() != (original with { End = original.End - 4 }))
            throw new Exception("Subtitle trim end");
        UndoEdit();
        Gesture(null, 4, transfer: true);
        var moved = document.ReadCaptions(sequence);
        if (moved.Tracks[0].Cues.Count != 0 || moved.Tracks[1].Cues.Count != 3 ||
            moved.Tracks[1].Cues[1] != (original with { Start = original.Start + 4, End = original.End + 4 }))
            throw new Exception($"Subtitle overwrite transfer: {status.Text}");
        UndoEdit();
        Gesture(null, 0);
        SendKey(timeline, Key.Delete, KeyModifiers.None);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Count != 0) throw new Exception("Delete selected subtitle");
        UndoEdit();
        Gesture(null, 0, clicks: 2);
        if (originalCue?.Id != original.Id) throw new Exception("Double click did not open cue editor");
        Console.WriteLine("TIMELINE_CUE_EDIT_OK");
    }
}
