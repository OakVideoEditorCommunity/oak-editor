using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Inject a workspace keystroke with its modifiers.</summary>
    private static void SendKey(Control target, Key key, KeyModifiers modifiers = KeyModifiers.Control)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers });
    }

    /// <summary>Select a library entry through a single click.</summary>
    private static void ClickEffectItem(Button button)
    {
        if (!button.IsEffectivelyEnabled) throw new Exception($"Disabled button {button.Content}");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>Simulate activation by double click.</summary>
    private void DoubleClickEffectItem(Button button)
    {
        if (!button.IsEffectivelyEnabled) throw new Exception($"Disabled button {button.Content}");
        using var pointer = new Pointer(9001, PointerType.Mouse, true);
        var origin = button.TranslatePoint(new Point(2, 2), this) ?? new Point(2, 2);
        button.RaiseEvent(new PointerPressedEventArgs(button, pointer, this, origin, 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 2));
        button.RaiseEvent(new PointerReleasedEventArgs(button, pointer, this, origin, 1,
            new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
    }

    /// <summary>Exercise the selection and activation sequence.</summary>
    private static void ApplyEffectItem(Button button)
    {
        if (!button.IsEffectivelyEnabled) throw new Exception($"Disabled button {button.Content}");
        SendKey(button, Key.Enter, KeyModifiers.None);
    }

    /// <summary>Check highlighting independently of graph changes.</summary>
    private static void CheckEffectSelected(Button button, bool selected)
    {
        IBrush background = selected ? Panels.Accent : Panels.Surface;
        IBrush foreground = selected ? Panels.OnAccent : Panels.Text;
        if (!ReferenceEquals(button.Background, background) ||
            !ReferenceEquals(button.Resources["ButtonBackground"], background) ||
            !Equals(button.Foreground, foreground) ||
            !Equals(button.Resources["ButtonForeground"], foreground))
            throw new Exception($"Effect selection style {button.Content}");
    }

    /// <summary>Exercise navigation and focus between workspace controls.</summary>
    private void VerifyNavigation()
    {
        foreach (var unit in new[] { PointerWheelPlatformDeltaUnit.Value120, PointerWheelPlatformDeltaUnit.Detents,
            PointerWheelPlatformDeltaUnit.Lines, PointerWheelPlatformDeltaUnit.Pixels })
        {
            var input = new Vector(0, -.25);
            if (TimelineView.ScrollDelta(input, unit, KeyModifiers.None) !=
                (unit == PointerWheelPlatformDeltaUnit.Pixels ? new TimelineWheel(0, -.25, 0) : new TimelineWheel(-.25, 0, 0)))
                throw new Exception($"Wrong timeline axis {unit}");
        }
        using var pointer = new Pointer(1, PointerType.Mouse, true);
        // Inject a wheel event with platform-specific units.
        void Wheel(Control target, Vector delta, KeyModifiers modifiers = KeyModifiers.None)
        {
            target.RaiseEvent(new PointerWheelEventArgs(target, pointer, this, default, 0, new(), modifiers, delta));
        }
        var scroll = timeline.DropSurface.GetVisualAncestors().OfType<ScrollViewer>().First();
        timeline.UpdateLayout();
        scroll.Offset = default;
        Wheel(scroll, new(-1, -1));
        if (scroll.Offset.X != 48 || scroll.Offset.Y <= 0 || timeline.Head != 0)
            throw new Exception($"Two-axis timeline navigation {scroll.Offset}");
        timeline.UpdateLayout();
        if (Canvas.GetTop(timeline.ruler) != scroll.Offset.Y) throw new Exception("Time ruler scrolled out of view");
        Wheel(scroll, new(0, -1), KeyModifiers.Shift);
        if (scroll.Offset.X != 96) throw new Exception("Shift scroll");
        Wheel(scroll, new(1, 0), KeyModifiers.Shift);
        if (scroll.Offset.X != 48) throw new Exception("Touchpad horizontal scroll");
        double beforeControl = timeline.CanvasWidth;
        Wheel(scroll, new(0, 1), KeyModifiers.Control);
        if (scroll.Offset.X != 48 || scroll.Offset.Y != 0 || timeline.CanvasWidth != beforeControl)
            throw new Exception("Ctrl wheel must scroll vertically without zooming");
        Wheel(scroll, new(0, -1), KeyModifiers.Control);
        if (scroll.Offset.X != 48 || scroll.Offset.Y <= 0 || timeline.CanvasWidth != beforeControl)
            throw new Exception("Ctrl wheel did not return to the lower tracks");
        foreach (var mod in new[] { KeyModifiers.Alt, KeyModifiers.Meta })
        {
            double oldWidth = timeline.CanvasWidth;
            Wheel(scroll, new(0, 1), mod);
            if (timeline.CanvasWidth <= oldWidth) throw new Exception("Missing pointer zoom");
            Wheel(scroll, new(0, -1), mod);
            if (Math.Abs(timeline.CanvasWidth - oldWidth) > .01) throw new Exception("Zoom drift");
        }
        double oldScale = timeline.CanvasWidth;
        timeline.ToggleFit();
        if (scroll.Offset.X != 0) throw new Exception("Fit ignored timeline origin");
        timeline.ToggleFit();
        if (Math.Abs(timeline.CanvasWidth - oldScale) > .01) throw new Exception("Fit scale drift");
        scroll.Offset = default;
        var tabs = left.Children.OfType<ScrollViewer>().Single();
        var buttons = ((StackPanel)tabs.Content!).Children.OfType<Button>().ToArray();
        tabs.Offset = default;
        var limit = Math.Max(0, tabs.Extent.Width - tabs.Viewport.Width);
        Wheel(tabs, new(0, -1));
        if (tabs.Offset.X != Math.Min(48, limit)) throw new Exception($"Unexpected tab scroll {tabs.Offset} {tabs.Viewport} {tabs.Extent} {left.Bounds}");
        tabs.Offset = default;
        tabs.MaxWidth = 100;
        tabs.UpdateLayout();
        Wheel(tabs, new(0, -1));
        if (tabs.Offset.X != 48) throw new Exception($"Overflow wheel {tabs.Offset}");
        Wheel(tabs, new(.5, .1));
        if (tabs.Offset.X != 24) throw new Exception("Fractional horizontal wheel");
        tabs.MaxWidth = double.PositiveInfinity;
        tabs.UpdateLayout();
        SendKey(buttons[0], Key.Left, KeyModifiers.None);
        if (!effectLibrary.IsEffectivelyVisible) throw new Exception("Tab wrap");
        SendKey(buttons[^1], Key.Right, KeyModifiers.None);
        if (!sourceViewer.IsEffectivelyVisible) throw new Exception("Tab restore");
        SendKey(buttons[0], Key.Up, KeyModifiers.None);
        if (!sourceViewer.IsEffectivelyVisible) throw new Exception("Unexpected tab change");
        // Double-click the project tab and verify that closing the floating
        // window restores its original slot without duplicating it.
        var project = buttons[1];
        Point origin = project.TranslatePoint(new Point(5, 5), this)!.Value;
        // Simulate keyboard traversal of focused controls.
        void PressTab(int count) => project.RaiseEvent(new PointerPressedEventArgs(project, pointer, this, origin, 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, count));
        PressTab(1);
        project.RaiseEvent(new PointerReleasedEventArgs(project, pointer, this, origin, 1,
            new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        if (TopLevel.GetTopLevel(project) != this) throw new Exception("Click detached project tab");
        PressTab(2);
        var tools = OwnedWindows.Single(w => w.Title == Labels.Project);
        tools.Close();
        left.Select(0);
        UpdateLayout();
    }

    /// <summary>Check that filtering stays visible while effects scroll.</summary>
    private void VerifyEffectLibraryScroll()
    {
        using var pointer = new Pointer(9002, PointerType.Mouse, true);
        left.Select(3);
        UpdateLayout();
        Check();
        var detached = left.FloatPanel(3);
        try
        {
            detached.Height = 490;
            detached.UpdateLayout();
            double tall = Check();
            detached.Height = 240;
            detached.UpdateLayout();
            double compact = Check();
            if (compact >= tall) throw new Exception("Effect library viewport did not follow floating height");
        }
        finally
        {
            detached.Close();
            left.Select(0);
            UpdateLayout();
        }

        // Compare control placement with the visible region.
        double Check()
        {
            UpdateLayout();
            if (!effectLibrary.GetVisualAncestors().Contains(effectLibraryScroll) ||
                effectKind.GetVisualAncestors().Contains(effectLibraryScroll) ||
                effectSearch.GetVisualAncestors().Contains(effectLibraryScroll) ||
                !effectKind.IsEffectivelyVisible || !effectSearch.IsEffectivelyVisible)
                throw new Exception("Effect library header must stay outside the list scroller");
            double limit = effectLibraryScroll.Extent.Height - effectLibraryScroll.Viewport.Height;
            if (limit <= 0) throw new Exception("Effect library list has no vertical overflow");
            var top = TopLevel.GetTopLevel(effectKind)!;
            Point kind = effectKind.TranslatePoint(default, top)!.Value;
            Point search = effectSearch.TranslatePoint(default, top)!.Value;
            effectLibraryScroll.Offset = default;
            effectLibrary.RaiseEvent(new PointerWheelEventArgs(effectLibrary, pointer, top, default, 0,
                new(), KeyModifiers.None, new Vector(0, -1)));
            UpdateLayout();
            if (effectLibraryScroll.Offset.Y <= 0 || effectLibraryScroll.Offset.Y > limit)
                throw new Exception("Effect library list did not scroll");
            if (effectKind.TranslatePoint(default, top)!.Value != kind ||
                effectSearch.TranslatePoint(default, top)!.Value != search)
                throw new Exception("Effect library header scrolled with the list");
            effectLibraryScroll.Offset = default;
            UpdateLayout();
            return effectLibraryScroll.Viewport.Height;
        }
    }

    /// <summary>Exercise resizing between neighboring dock groups.</summary>
    private void VerifyDockSplitters()
    {
        UpdateLayout();
        var top = (Grid)shellBody.Children[0];
        var vertical = top.Children.OfType<GridSplitter>().ToArray();
        var horizontal = shellBody.Children.OfType<GridSplitter>().Single();
        if (vertical.Length != 2 || top.ColumnDefinitions.Count != 5 || shellBody.RowDefinitions.Count != 3 ||
            Grid.GetColumn(left) != 0 || Grid.GetColumn(vertical[0]) != 1 ||
            Grid.GetColumn((Control)center.Parent!) != 2 || Grid.GetColumn(vertical[1]) != 3 ||
            Grid.GetColumn(right) != 4 || Grid.GetRow(top) != 0 ||
            Grid.GetRow(horizontal) != 1 || Grid.GetRow(lower) != 2)
            throw new Exception("Dock splitter track indices");
        if (top.ColumnDefinitions[0].Width.Value != 22 || !top.ColumnDefinitions[0].Width.IsStar ||
            top.ColumnDefinitions[2].Width.Value != 51 || !top.ColumnDefinitions[2].Width.IsStar ||
            top.ColumnDefinitions[4].Width.Value != 27 || !top.ColumnDefinitions[4].Width.IsStar ||
            shellBody.RowDefinitions[0].Height.Value != 53 || !shellBody.RowDefinitions[0].Height.IsStar ||
            shellBody.RowDefinitions[2].Height.Value != 47 || !shellBody.RowDefinitions[2].Height.IsStar)
            throw new Exception("Dock splitter changed initial ratios");
        if (vertical.Any(s => s.ResizeDirection != GridResizeDirection.Columns ||
                              s.ResizeBehavior != GridResizeBehavior.PreviousAndNext || s.Cursor == null ||
                              s.Bounds.Width < 5) ||
            horizontal.ResizeDirection != GridResizeDirection.Rows ||
            horizontal.ResizeBehavior != GridResizeBehavior.PreviousAndNext || horizontal.Cursor == null ||
            horizontal.Bounds.Height < 5)
            throw new Exception("Dock splitter direction, cursor or grab width");
        if (top.ColumnDefinitions[0].MinWidth <= 0 || top.ColumnDefinitions[2].MinWidth <= 0 ||
            top.ColumnDefinitions[4].MinWidth <= 0 ||
            shellBody.RowDefinitions[0].MinHeight <= 0 || shellBody.RowDefinitions[2].MinHeight <= 0)
            throw new Exception("Dock splitter minimum sizes");
        var initialColumns = top.ColumnDefinitions.Select(definition => definition.Width).ToArray();
        var initialRows = shellBody.RowDefinitions.Select(definition => definition.Height).ToArray();
        // Return to the baseline layout between gestures.
        void RestoreLayout()
        {
            for (int i = 0; i < initialColumns.Length; i++) top.ColumnDefinitions[i].Width = initialColumns[i];
            for (int i = 0; i < initialRows.Length; i++) shellBody.RowDefinitions[i].Height = initialRows[i];
            UpdateLayout();
        }
        using var pointer = new Pointer(57, PointerType.Mouse, true);
        // Move the pointer onto a divider.
        void Hover(Control target, bool entered)
        {
            var point = target.TranslatePoint(new Point(1, 1), this)!.Value;
            if (entered)
                target.RaiseEvent(new PointerEventArgs(PointerEnteredEvent, target, pointer, this, point, 0,
                    new(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
            else
                target.RaiseEvent(new PointerEventArgs(PointerExitedEvent, target, pointer, this, point, 0,
                    new(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
        }
        // Simulate dragging a dock boundary.
        void Drag(Control target, Vector delta)
        {
            var origin = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), this)!.Value;
            target.RaiseEvent(new PointerPressedEventArgs(target, pointer, this, origin, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            target.RaiseEvent(new PointerEventArgs(PointerMovedEvent, target, pointer, this, origin + delta, 1,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            target.RaiseEvent(new PointerReleasedEventArgs(target, pointer, this, origin + delta, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            UpdateLayout();
        }
        try
        {
            Hover(vertical[0], true);
            if (vertical[0].Background != Panels.Accent) throw new Exception("Dock splitter hover color");
            Hover(vertical[0], false);
            if (vertical[0].Background != Separator) throw new Exception("Dock splitter hover reset");
            double leftBefore = left.Bounds.Width, centerBefore = center.Bounds.Width;
            Drag(vertical[0], new Vector(48, 0));
            if (left.Bounds.Width <= leftBefore + 10 || center.Bounds.Width >= centerBefore - 10)
                throw new Exception($"Dock column drag {leftBefore}->{left.Bounds.Width} {centerBefore}->{center.Bounds.Width}");
            RestoreLayout();
            double rightBefore = right.Bounds.Width;
            centerBefore = center.Bounds.Width;
            Drag(vertical[1], new Vector(-40, 0));
            if (right.Bounds.Width <= rightBefore + 10 || center.Bounds.Width >= centerBefore - 10)
                throw new Exception($"Dock second column drag {rightBefore}->{right.Bounds.Width} {centerBefore}->{center.Bounds.Width}");
            RestoreLayout();
            double topBefore = top.Bounds.Height, lowerBefore = lower.Bounds.Height;
            Drag(horizontal, new Vector(0, 36));
            if (top.Bounds.Height <= topBefore + 10 || lower.Bounds.Height >= lowerBefore - 10)
                throw new Exception($"Dock row drag {topBefore}->{top.Bounds.Height} {lowerBefore}->{lower.Bounds.Height}");
            RestoreLayout();
            Drag(vertical[0], new Vector(-5000, 0));
            if (left.Bounds.Width < top.ColumnDefinitions[0].MinWidth - .5 ||
                left.Bounds.Width > top.ColumnDefinitions[0].MinWidth + 1)
                throw new Exception($"Dock column minimum {left.Bounds.Width}");
            RestoreLayout();
            Drag(horizontal, new Vector(0, -5000));
            if (top.Bounds.Height < shellBody.RowDefinitions[0].MinHeight - .5 ||
                top.Bounds.Height > shellBody.RowDefinitions[0].MinHeight + 1)
                throw new Exception($"Dock row minimum {top.Bounds.Height}");
            RestoreLayout();
            activeGroup = center;
            TogglePanel();
            UpdateLayout();
            if (!center.IsEffectivelyVisible || left.IsEffectivelyVisible || right.IsEffectivelyVisible ||
                lower.IsEffectivelyVisible || vertical.Any(s => s.IsEffectivelyVisible) ||
                horizontal.IsEffectivelyVisible || Grid.GetColumn((Control)center.Parent!) != 2 ||
                Math.Abs(((Control)center.Parent!).Bounds.Width - top.Bounds.Width) > .5)
                throw new Exception("Dock splitter maximize indices");
            TogglePanel();
            UpdateLayout();
            if (!left.IsEffectivelyVisible || !center.IsEffectivelyVisible || !right.IsEffectivelyVisible ||
                !lower.IsEffectivelyVisible || !vertical.All(s => s.IsEffectivelyVisible) ||
                !horizontal.IsEffectivelyVisible ||
                top.ColumnDefinitions[0].Width.Value != 22 || !top.ColumnDefinitions[0].Width.IsStar ||
                top.ColumnDefinitions[2].Width.Value != 51 || !top.ColumnDefinitions[2].Width.IsStar ||
                top.ColumnDefinitions[4].Width.Value != 27 || !top.ColumnDefinitions[4].Width.IsStar ||
                shellBody.RowDefinitions[0].Height.Value != 53 || !shellBody.RowDefinitions[0].Height.IsStar ||
                shellBody.RowDefinitions[2].Height.Value != 47 || !shellBody.RowDefinitions[2].Height.IsStar)
                throw new Exception("Dock splitter restore indices");
            activeGroup = lower;
            TogglePanel();
            UpdateLayout();
            if (!lower.IsEffectivelyVisible || top.IsEffectivelyVisible || horizontal.IsEffectivelyVisible ||
                vertical.Any(s => s.IsEffectivelyVisible) ||
                Math.Abs(lower.Bounds.Width - shellBody.Bounds.Width) > .5 ||
                Math.Abs(lower.Bounds.Height - shellBody.Bounds.Height) > .5)
                throw new Exception("Dock lower maximize indices");
            TogglePanel();
            UpdateLayout();
            if (!top.IsEffectivelyVisible || !lower.IsEffectivelyVisible || !left.IsEffectivelyVisible ||
                !center.IsEffectivelyVisible || !right.IsEffectivelyVisible ||
                !vertical.All(s => s.IsEffectivelyVisible) || !horizontal.IsEffectivelyVisible)
                throw new Exception("Dock lower restore indices");
        }
        finally
        {
            if (enlarged != null) TogglePanel();
            RestoreLayout();
        }
    }

    /// <summary>Exercise transport controls through their buttons.</summary>
    private async Task VerifyTransportButtons(Viewer viewer, bool withAudio)
    {
        // Locate the requested playback control.
        T Find<T>(string label) where T : Control => viewer.GetVisualDescendants().OfType<T>()
            .Single(c => AutomationProperties.GetName(c) == label);
        // Trigger the chosen transport command.
        void Press(string label, long expected)
        {
            var button = Find<Button>(label);
            if (!button.IsEnabled || ToolTip.GetTip(button) as string != label) throw new Exception($"Missing {label} enabled={button.IsEnabled} position={viewer.Position}");
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (viewer.Position != expected ||
                Find<TextBlock>(Labels.CurrentTime).Text != Timecode.Format(expected, new(30, 1)))
                throw new Exception($"Transport {label} {viewer.Position}");
        }
        if (Find<TextBlock>(Labels.Duration).Text != (withAudio ? "00:00:01:00" : "00:00:00:03"))
            throw new Exception("Duration displayed last frame");
        Press(Labels.Last, withAudio ? 29 : 2);
        if (Find<Button>(Labels.Last).IsEnabled || Find<Button>(Labels.Next).IsEnabled)
            throw new Exception("Can step beyond last");
        var seek = Find<Slider>("Playback position");
        if (seek.Maximum != viewer.Position || seek.Value != viewer.Position || !seek.IsEnabled)
            throw new Exception("Playback slider did not follow transport");
        seek.Value = withAudio ? 14 : 1;
        if (viewer.Position != (withAudio ? 14 : 1)) throw new Exception("Playback slider seek");
        if (withAudio) Press(Labels.Previous, 13);
        Press(Labels.First, 0);
        if (Find<Button>(Labels.First).IsEnabled || Find<Button>(Labels.Previous).IsEnabled)
            throw new Exception("Can step before zero");
        Press(Labels.Next, 1);
        await viewer.Pending;
    }

    /// <summary>Check Space routing while timeline controls have focus.</summary>
    private async Task VerifyTimelineSpace()
    {
        long savedPosition = sequenceViewer.Position;
        // Compare transport state after the keystroke.
        void Expect(Control target, string context)
        {
            if (!target.Focus()) throw new Exception($"Missing timeline focus: {context}");
            transport.Stop();
            SendKey(target, Key.Space, KeyModifiers.None);
            if (transport.Active != sequenceViewer) throw new Exception($"Space did not play sequence in {context}");
            SendKey(target, Key.Space, KeyModifiers.None);
            if (transport.Active != null) throw new Exception($"Space did not pause sequence in {context}");
        }
        try
        {
            var seq = selected!.Value;
            var video = document.Tracks(seq.Id).First(t => t.Media == TrackMedia.Video && t.Index == 0);
            var clip = timeline.GetVisualDescendants().OfType<Button>()
                .First(b => b.Content is TextBlock && timeline.IsClipButton(b));
            var header = timeline.GetVisualDescendants().OfType<StackPanel>()
                .Single(p => Equals(p.Tag, video.Id));
            var trackButton = timeline.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Single(b => b.Content as string == "V1");
            var magnet = timeline.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Single(b => Equals(b.Content, Labels.Snap));
            Expect(timeline, "blank timeline");
            Expect(clip, "clip");
            bool targetState = trackButton.IsChecked == true;
            Expect(header, "track header");
            Expect(trackButton, "track header button");
            if ((trackButton.IsChecked == true) != targetState) throw new Exception("Space toggled track header button");
            long blocks = timeline.BlockCount;
            Expect(split, "timeline toolbar button");
            if (timeline.BlockCount != blocks) throw new Exception("Space activated toolbar split button");
            bool snap = magnet.IsChecked == true;
            Expect(magnet, "timeline toolbar toggle");
            if ((magnet.IsChecked == true) != snap) throw new Exception("Space activated toolbar toggle");
            // Text input keeps ownership of Space.
            right.Select(4);
            UpdateLayout();
            if (!title.Focus()) throw new Exception("Missing text focus for space");
            transport.Stop();
            SendKey(title, Key.Space, KeyModifiers.None);
            if (transport.Active != null) throw new Exception("Space in text input started playback");
            // Detached timeline window routes Space even when the window chrome has focus.
            var detached = lower.FloatPanel(0);
            try
            {
                await Task.Delay(80);
                detached.UpdateLayout();
                if (TopLevel.GetTopLevel(timeline) != detached) throw new Exception("Timeline did not float");
                Expect(timeline, "floating timeline");
                SendKey(detached, Key.Space, KeyModifiers.None);
                if (transport.Active != sequenceViewer) throw new Exception("Space missed floating window");
                SendKey(detached, Key.Space, KeyModifiers.None);
                if (transport.Active != null) throw new Exception("Space did not pause floating window");
            }
            finally
            {
                detached.Close();
                for (int i = 0; i < 80 && TopLevel.GetTopLevel(timeline) != this; i++) await Task.Delay(20);
                UpdateLayout();
            }
            split.Focus();
            SendKey(split, Key.Space, KeyModifiers.None);
            if (transport.Active != sequenceViewer) throw new Exception("Missing Space before Shift+Space");
            SendKey(split, Key.Space, KeyModifiers.Shift);
            if (transport.Active != sequenceViewer)
                throw new Exception("Shift+Space toggled sequence playback");
            SendKey(split, Key.Space, KeyModifiers.None);
            if (transport.Active != null) throw new Exception("Space did not pause after Shift+Space");
            // Shortcut customization still owns the Space binding.
            SetShortcuts(ShortcutFile.Parse("playpause\talt-f8"));
            try
            {
                split.Focus();
                SendKey(split, Key.Space, KeyModifiers.None);
                if (transport.Active != null) throw new Exception("Remapped play/pause still used Space");
                SendKey(split, Key.F8, KeyModifiers.Alt);
                if (transport.Active != sequenceViewer) throw new Exception("Remapped play/pause did not start");
                SendKey(split, Key.F8, KeyModifiers.Alt);
                if (transport.Active != null) throw new Exception("Remapped play/pause did not stop");
                SetShortcuts(ShortcutFile.Parse("playpause\t"));
                split.Focus();
                SendKey(split, Key.Space, KeyModifiers.None);
                if (transport.Active != null) throw new Exception("Unbound play/pause still used Space");
            }
            finally { SetShortcuts(new()); }
            SetShortcuts(ShortcutFile.Parse("playpause\t\nloop\tspace"));
            try
            {
                bool looping = sequenceViewer.LoopPlayback;
                split.Focus();
                SendKey(split, Key.Space, KeyModifiers.None);
                if (transport.Active != null || sequenceViewer.LoopPlayback == looping)
                    throw new Exception("Custom Space command did not run");
                SendKey(split, Key.Space, KeyModifiers.None);
                if (transport.Active != null || sequenceViewer.LoopPlayback != looping)
                    throw new Exception("Custom Space command did not restore");
            }
            finally { SetShortcuts(new()); }
            Console.WriteLine("TIMELINE_SPACE_OK");
        }
        finally
        {
            transport.Stop();
            sequenceViewer.Seek(savedPosition);
            UpdateLayout();
        }
    }

    private static bool TestChinese => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";

    /// <summary>Verify menu strings for the selected language.</summary>
    private void VerifyMenuLanguage()
    {
        string title = "Oak";
        string file = TestChinese ? "文件(F)" : "File(F)";
        if (Title != title || menu.Items[0] is not MenuItem item || !Equals(item.Header, file))
            throw new Exception($"Expected {title} and {file}");
    }

    /// <summary>Exercise binding edits through the preferences UI.</summary>
    private static async Task VerifyShortcutEditor(Window prefs)
    {
        foreach (var action in Shortcuts.Registry)
        foreach (string key in action.Keys)
        {
            var gesture = Shortcuts.Parse(key) ?? throw new Exception($"Unmapped shortcut {key}");
            if (!gesture.Equals(Shortcuts.Parse(Shortcuts.Format(gesture.Key, gesture.KeyModifiers)!)))
                throw new Exception($"Shortcut round trip {key}");
        }
        foreach (string bad in new[] { "ctrl-ctrl-a", "shift-", "bad-q", "f99", "alt-500" })
            if (Shortcuts.Parse(bad) != null) throw new Exception("Malformed shortcut");
        var parsed = ShortcutFile.Parse("openproj\talt-o\nopenproj\tctrl-ctrl-o\nfuture\tunknown\nsplit\t", Shortcuts.Valid);
        if (parsed["openproj"] != "alt-o" || parsed["future"] != "unknown" || parsed["split"] != "")
            throw new Exception("Rust override parsing");
        foreach (var collision in new[] { "loop\tsecondary-s", "loop\tf8\nadd:empty\tf8", "delete\tsecondary-s", "split\tctrl-shift-l", "linkunlink\tsecondary-o\nopenproj\tsecondary-l" })
        {
            try { Shortcuts.Build(ShortcutFile.Parse(collision)); throw new Exception("Conflicting shortcut accepted"); }
            catch (InvalidDataException) { }
        }
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(temp.FullName, "shortcuts");
            parsed.Save(path, false);
            if (Shortcuts.Load(path)["openproj"] != "alt-o") throw new Exception("Shortcut import");
        }
        finally { temp.Delete(true); }
        foreach (string key in new[] { "cmd-f1", "super-alt-f24", "win-ctrl-f3", "tab", "shift-tab",
            "numpad0", "secondary-numpad9" })
        {
            var gesture = Shortcuts.Parse(key)!;
            if (!gesture.Equals(Shortcuts.Parse(Shortcuts.Format(gesture.Key, gesture.KeyModifiers)!)))
                throw new Exception("Platform key");
        }
        if (Shortcuts.Format(Key.LeftCtrl, KeyModifiers.None) != null) throw new Exception("Modifier binding");
        var swap = Shortcuts.Build(ShortcutFile.Parse("openproj\tsecondary-n\nnewproj\tsecondary-o\nsplit\t\nredo\tinvalid"));
        if (swap[Shortcuts.Parse("secondary-k")!] != null || swap[Shortcuts.Parse("secondary-n")!]?.Key != Key.O ||
            swap[Shortcuts.Parse("secondary-o")!]?.Key != Key.N || swap.Count != 3)
            throw new Exception("Shortcut swap/unbind");
        // Find a shortcut control inside the dialog.
        T Find<T>(string tag) where T : Control =>
            prefs.GetVisualDescendants().OfType<T>().Single(c => Equals(c.Tag, tag));
        var list = Find<ListBox>("key-list");
        var record = Find<Button>("key-record");
        // Invoke the shortcut editor action.
        void Press(string id) => Find<Button>(id).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var search = Find<TextBox>("key-search");
        var preset = Shortcuts.Premiere(parsed);
        var routes = Shortcuts.Build(preset);
        if (preset["future"] != "unknown" || parsed["openproj"] != "alt-o" ||
            routes[Shortcuts.Parse("ctrl-n")!]?.Equals(Shortcuts.Parse("ctrl-shift-n")) != true ||
            routes[Shortcuts.Parse("a")!]?.Equals(Shortcuts.Parse("d")) != true)
            throw new Exception("Premiere preset routes");
        var resolved = Shortcuts.MergeBindings(preset,
            [new("split", "ctrl-b"), new("copy", "ctrl-b"), new("paste", "ctrl-shift-l")], out int skipped);
        if (skipped != 2 || resolved["newfolder"] != "" || resolved["split"] != "ctrl-b" ||
            Shortcuts.Build(resolved)[Shortcuts.Parse("ctrl-b")!]?.Equals(Shortcuts.Parse("ctrl-k")) != true)
            throw new Exception("Resolve shortcut collision");
        var imported = Shortcuts.MergeBindings(preset, ResolveShortcuts.Parse(
            "editBladeRazor := Ctrl+B\r\neditSnapping := N\r\neditBlade := B", out int ignored), out skipped);
        var mapped = Shortcuts.Build(imported);
        if (ignored + skipped != 0 ||
            mapped[Shortcuts.Parse("ctrl-b")!]?.Equals(Shortcuts.Parse("ctrl-k")) != true ||
            mapped[Shortcuts.Parse("n")!]?.Equals(Shortcuts.Parse("s")) != true ||
            mapped[Shortcuts.Parse("b")!]?.Equals(Shortcuts.Parse("c")) != true)
            throw new Exception("Resolve shortcut routes");
        Press("key-premiere");
        search.Text = "newseq";
        await Task.Delay(40);
        if (!Equals(record.Content, Shortcuts.Parse("ctrl-n")!.ToString())) throw new Exception("Premiere preset UI");
        Press("key-defaults");
        search.Text = "notfound-928";
        await Task.Delay(40);
        if (record.IsEnabled) throw new Exception("Recording without an action");
        search.Text = "openproj";
        await Task.Delay(40);
        if (list.ItemCount != 1) throw new Exception("Shortcut search");
        Press("key-clear");
        Press("key-reset");
        Press("key-record");
        SendKey(record, Key.Escape, KeyModifiers.None);
        Press("key-record");
        SendKey(record, Key.L);
        Press("key-record");
        SendKey(record, Key.S);
        Press("key-defaults");
        Press("key-record");
        SendKey(record, Key.Tab, KeyModifiers.None);
        if (!Equals(record.Content, Shortcuts.Parse("tab")!.ToString())) throw new Exception("Tab recording");
        Press("key-record");
        SendKey(record, Key.NumPad7, KeyModifiers.None);
        if (!Equals(record.Content, Shortcuts.Parse("numpad7")!.ToString())) throw new Exception("Numpad recording");
        Press("key-record");
        SendKey(record, Key.F8, KeyModifiers.Alt);
    }

    /// <summary>Check which tools remain exposed in the main menu.</summary>
    private void VerifyToolsMenu()
    {
        var windows = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, Labels.WindowMenu));
        var tools = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, Labels.ToolsMenu));
        var windowPanels = windows.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToArray();
        var toolItems = tools.Items.OfType<MenuItem>().ToArray();
        var toolLeaves = toolItems.Where(m => m.Items.Count == 0).ToArray();
        foreach (var panel in new[] { Labels.Effects, Labels.Cameras, Labels.Captions, Labels.Nodes, Labels.Ai })
        {
            if (!windowPanels.Contains(panel)) throw new Exception($"Window menu missing panel {panel}");
            if (toolItems.Any(m => Equals(m.Header, panel))) throw new Exception($"Duplicate panel in Tools {panel}");
        }
        foreach (var tool in TimelineView.Tools)
        {
            if (toolLeaves.Any(m => Equals(m.Header, tool.Label)))
                throw new Exception($"Duplicate timeline tool in Tools {tool.Key}");
        }
        if (toolLeaves.Any(m => Equals(m.Header, Labels.Snap)))
            throw new Exception("Duplicate snap toggle in Tools");
        var add = toolItems.SingleOrDefault(m => Equals(m.Header, Local("添加", "Add")) && m.Items.Count > 0)
            ?? throw new Exception("Missing Add submenu");
        string[] expectedAdd =
        [
            Labels.Translate("menu.tools.addable.subtitle", Local("添加字幕", "Add subtitle")),
            Labels.Translate("menu.tools.addable.title", Local("添加标题", "Add title")),
            .. Enum.GetValues<VideoGenerator>().Select(GeneratorLabel),
            Labels.Translate("menu.tools.addable.tone", Local("测试音", "Test Tone"))
        ];
        if (!add.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()).SequenceEqual(expectedAdd) ||
            add.Items.OfType<MenuItem>().Count() != expectedAdd.Length)
            throw new Exception("Add submenu contents");
        // Capture snapping state for command checks.
        bool SnapState()
        {
            UpdateLayout();
            return timeline.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Single(b => Equals(b.Content, Labels.Snap)).IsChecked == true;
        }
        bool snap = SnapState();
        try
        {
            foreach (var tool in TimelineView.Tools)
            {
                split.Focus();
                SendKey(split, tool.Key, KeyModifiers.None);
                if (timeline.Tool != tool.Tool || timeline.ToolKey != tool.Key)
                    throw new Exception($"Select tool {tool.Key}");
            }
            timeline.SelectTool(Key.V);
            split.Focus();
            SendKey(split, Key.S, KeyModifiers.None);
            if (SnapState() == snap) throw new Exception("Snap shortcut inactive");
            SendKey(split, Key.S, KeyModifiers.None);
            if (SnapState() != snap) throw new Exception("Snap shortcut did not restore");
            SetShortcuts(ShortcutFile.Parse("pointertool\talt-f8\nsnapping\talt-f9"));
            timeline.SelectTool(Key.C);
            split.Focus();
            SendKey(split, Key.V, KeyModifiers.None);
            if (timeline.ToolKey != Key.C) throw new Exception("Old pointer shortcut active");
            SendKey(split, Key.S, KeyModifiers.None);
            if (SnapState() != snap) throw new Exception("Old snap shortcut active");
            SendKey(split, Key.F8, KeyModifiers.Alt);
            if (timeline.ToolKey != Key.V || timeline.Tool != null)
                throw new Exception("Rebound pointer shortcut");
            split.Focus();
            SendKey(split, Key.F9, KeyModifiers.Alt);
            if (SnapState() == snap) throw new Exception("Rebound snap shortcut");
            SendKey(split, Key.F9, KeyModifiers.Alt);
            if (SnapState() != snap) throw new Exception("Rebound snap restore");
            SetShortcuts(ShortcutFile.Parse("snapping\t"));
            split.Focus();
            SendKey(split, Key.S, KeyModifiers.None);
            if (SnapState() != snap) throw new Exception("Unbound snap shortcut active");
        }
        finally
        {
            SetShortcuts(new());
            timeline.SelectTool(Key.V);
            if (SnapState() != snap) timeline.ToggleSnap();
        }
    }

    /// <summary>Check the menu against expected commands.</summary>
    internal async Task Verify(string media)
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        VerifyMenuLanguage();
        foreach (string notes in new[] { "", "**Read me**" })
        {
            picking = notes.Length == 0;
            var pendingNotice = NotifyWhenReady(new("v99.0.0", notes));
            if (picking && OwnedWindows.Count != 0) throw new Exception("Interrupted file picker");
            picking = false;
            await pendingNotice.WaitAsync(TimeSpan.FromSeconds(2));
            var update = OwnedWindows.Single();
            update.UpdateLayout();
            if (!update.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("v99.0.0") == true))
                throw new Exception("Release prompt missing version");
            update.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        SendKey(this, Key.OemComma);
        var prefs = OwnedWindows.Single();
        prefs.UpdateLayout();
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        double preferredHeight = screen == null ? 500 : Math.Clamp(screen.WorkingArea.Height / screen.Scaling - 64, 320, 760);
        if (prefs.Width != 550 || Math.Abs(prefs.Height - preferredHeight) > 1)
            throw new Exception("Preferences did not adapt to the monitor work area");
        var tabs = prefs.GetVisualDescendants().OfType<TabControl>().Single(c => Equals(c.Tag, "preferences-tabs"));
        if (tabs.SelectedIndex != 0) throw new Exception("Preferences general tab");
        tabs.SelectedIndex = 6;
        prefs.UpdateLayout();
        var storage = prefs.GetVisualDescendants().OfType<ComboBox>().Single(c => Equals(c.Tag, "library-backend"));
        var bookmark = prefs.GetVisualDescendants().OfType<TextBox>().Single(c => Equals(c.Tag, "pg-bookmark"));
        var serviceBookmark = prefs.GetVisualDescendants().OfType<TextBox>().Single(c => Equals(c.Tag, "pg-service-bookmark"));
        if (storage.SelectedIndex != 0 || bookmark.IsEnabled || serviceBookmark.IsEnabled)
            throw new Exception("Unexpected startup library");
        storage.SelectedIndex = 1;
        if (!bookmark.IsEnabled || !serviceBookmark.IsEnabled) throw new Exception("Missing PostgreSQL settings");
        bookmark.Text = "postgres://oak@localhost/fixture";
        serviceBookmark.Text = "https://svc.example.com/fixture";
        storage.SelectedIndex = 0;
        if (bookmark.IsEnabled || serviceBookmark.IsEnabled)
            throw new Exception("PostgreSQL enabled with SQLite selected");
        var projectNumbers = prefs.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
        projectNumbers.Single(n => n.Maximum == 60).Value = 1.25m;
        projectNumbers.Single(n => n.Maximum == 86400).Value = 0;
        tabs.SelectedIndex = 2;
        prefs.UpdateLayout();
        await VerifyShortcutEditor(prefs);
        tabs.SelectedIndex = 4;
        prefs.UpdateLayout();
        var bitDepth = prefs.GetVisualDescendants().OfType<ComboBox>().Single(b => Equals(b.Tag, "display-depth"));
        if (bitDepth.IsEnabled == WindowBackend.SdrOnly || bitDepth.SelectedIndex != (WindowBackend.SdrOnly ? 1 : 0))
            throw new Exception("Preview depth not matched to backend");
        bitDepth.SelectedIndex = 1;
        tabs.SelectedIndex = 3;
        prefs.UpdateLayout();
        var devices = prefs.GetVisualDescendants().OfType<ComboBox>()
            .Where(box => box.Tag is "output-device" or "input-device").ToArray();
        for (int i = 0; devices.Any(d => d.ItemsSource == null) && i < 200; i++) await Task.Delay(25);
        if (devices.Length != 2 || devices.Any(d => d.SelectedIndex != 0 || d.ItemCount < 1))
            throw new Exception("Audio device defaults");
        if (Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") == "private")
        {
            var output = devices.Single(d => Equals(d.Tag, "output-device"));
            if (output.ItemCount > 1) output.SelectedIndex = 1;
        }
        Console.WriteLine($"AUDIO_DEVICES_OK {devices[0].ItemCount - 1}/{devices[1].ItemCount - 1}");
        tabs.SelectedIndex = 1;
        prefs.UpdateLayout();
        var numbers = prefs.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
        if (numbers.Length != 3) throw new Exception("Proxy size and quality");
        var savePrefs = prefs.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Labels.Apply));
        numbers[0].Value = 721;
        savePrefs.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!prefs.IsVisible) throw new Exception("Odd proxy dimension accepted");
        numbers[0].Value = 1280;
        savePrefs.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (prefs.IsVisible) throw new Exception("Valid proxy defaults rejected");
        if (preferences.StartWithPostgres || preferences.PostgresBookmark != "postgres://oak@localhost/fixture" ||
            preferences.LibraryService != "https://svc.example.com/fixture")
            throw new Exception("Library preferences lost");
        if (preferences is not { TransitionSeconds: 1.25m, SnapshotSeconds: 0 })
            throw new Exception("Project timing preferences lost");
        if (preferences.DisplayBits != (WindowBackend.SdrOnly ? 10 : 8)) throw new Exception("Bit depth not saved");
        var requested = new List<Operation>();
        chooseFile = op => { requested.Add(op); return Task.FromResult<string?>(null); };
        SendKey(this, Key.O);
        if (requested.Count != 0) throw new Exception("Original binding still active");
        SendKey(this, Key.F8, KeyModifiers.Alt);
        if (!requested.SequenceEqual([Operation.Open])) throw new Exception("Custom shortcut did not open picker");
        SetShortcuts(ShortcutFile.Parse("linkunlink\tf8"));
        requested.Clear();
        SendKey(this, Key.F8, KeyModifiers.None);
        SendKey(this, Key.L);
        if (!requested.SequenceEqual([Operation.Library])) throw new Exception("Welcome library shortcut");
        requested.Clear();
        SetShortcuts(ShortcutFile.Parse("openlibrary\tf8"));
        SendKey(this, Key.L);
        SendKey(this, Key.F8, KeyModifiers.None);
        if (!requested.SequenceEqual([Operation.Library]) || commandItems["openlibrary"].InputGesture?.Key != Key.F8)
            throw new Exception("Welcome library remap");
        SetShortcuts(ShortcutFile.Parse("openlibrary\t"));
        SendKey(this, Key.L);
        if (requested.Count != 1 || commandItems["openlibrary"].InputGesture != null)
            throw new Exception("Welcome library unbind");
        SetShortcuts(new());
        requested.Clear();
        SendKey(this, Key.O);
        SendKey(this, Key.L);
        SendKey(this, Key.N, KeyModifiers.None);
        SendKey(this, Key.Q, KeyModifiers.Alt);
        if (document != null || picking || !requested.SequenceEqual([Operation.Open, Operation.Library]))
            throw new Exception("Cancelled picker or shortcut interception");
        Begin(EditorSession.Create());
        var originalProject = document;
        var launch = launchProject;
        var launches = new List<string[]>();
        launchProject = (start, _) => launches.Add(start.ArgumentList.ToArray());
        // Compare child launch arguments including platform-specific prefixes.
        void ExpectLaunch(string[] actual, params string[] tail)
        {
            var expected = new List<string>();
            if (App.SdrPreview) expected.Add("--sdr-preview");
            if (App.NoOpenFx) expected.Add("--no-ofx");
            else if (App.UseOpenFxWorker) expected.Add("--ofx-worker");
            expected.AddRange(tail);
            if (!actual.SequenceEqual(expected))
                throw new Exception($"Unexpected project launch arguments: {string.Join(' ', actual)}");
        }
        SendKey(this, Key.N);
        SendKey(this, Key.O);
        SendKey(this, Key.L, KeyModifiers.Control | KeyModifiers.Shift);
        launchProject = launch;
        string[] commands = ["--new-project", "--open-project", "--open-library"];
        if (document != originalProject || launches.Count != commands.Length)
            throw new Exception("Opening another project must preserve the working session");
        for (int i = 0; i < commands.Length; i++) ExpectLaunch(launches[i], commands[i]);
        SendKey(this, Key.I);
        SendKey(this, Key.S);
        SendKey(this, Key.S, KeyModifiers.Control | KeyModifiers.Shift);
        SendKey(this, Key.Z);
        SendKey(this, Key.Y);
        if (document == null || picking || !requested.SequenceEqual([Operation.Open, Operation.Library, Operation.Import, Operation.Save, Operation.Save]))
            throw new Exception("Cancelled project picker");
        chooseFile = ChooseFile;
        Create();
        if (menu.Items.Count != 8 || !undoItem.IsEnabled || rows.Children.Count < 1) throw new Exception("Missing controls");
        VerifyToolsMenu();
        var languages = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, Labels.ViewMenu))
            .Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Language"));
        foreach (string native in new[] { "English", "简体中文", "日本語", "Español" })
            if (!languages.Items.OfType<MenuItem>().Any(item => Equals(item.Header, native)))
                throw new Exception($"Missing native language label {native}");
        var windows = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, Labels.WindowMenu));
        // Resolve the panel associated with a window command.
        void WindowPanel(string name)
        {
            var item = windows.Items.OfType<MenuItem>().Single(x => Equals(x.Header, name));
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            UpdateLayout();
        }
        left.MovePanel(3, right, 1);
        left.Select(3);
        UpdateLayout();
        if (!effectLibrary.IsEffectivelyVisible || !effectLibrary.GetVisualAncestors().Contains(right))
            throw new Exception("Dock across groups");
        var dockFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var detachedHistory = right.FloatPanel(1);
            var detachedCaptions = right.FloatPanel(2);
            left.MovePanel(3, right, 1); // A no-op drag must keep the hidden slots after Effects.
            detachedCaptions.UpdateLayout();
            detachedHistory.UpdateLayout();
            left.SaveGroups(dockFile);
            left.ResetGroups();
            left.LoadGroups(dockFile);
            UpdateLayout();
            var restored = OwnedWindows.Single(w => w.Title == Labels.History);
            if (!effectLibrary.IsEffectivelyVisible || !effectLibrary.GetVisualAncestors().Contains(right) ||
                TopLevel.GetTopLevel(history) != restored) throw new Exception("Panel layout restore");
            var restoredCaptions = OwnedWindows.Single(w => w.Title == Labels.Captions);
            restored.Close();
            restoredCaptions.Close();
            // Check visible ordering of menu items.
            void CheckOrder()
            {
                left.SaveGroups(dockFile);
                var saved = DockLayout.Load(dockFile, [4, 2, 5, 1]);
                if (!saved.Groups[2].Select(t => (t.Home, t.Panel)).SequenceEqual(
                    [(2, 0), (0, 3), (2, 1), (2, 2), (2, 3), (2, 4)]))
                    throw new Exception("Reversed floating tab order");
            }
            CheckOrder();
            var firstWindow = right.FloatPanel(1);
            right.FloatPanel(2).Close();
            firstWindow.Close();
            CheckOrder();
            Console.WriteLine("DOCK_RESTORE_OK");
        }
        finally { File.Delete(dockFile); }
        WindowPanel(Labels.Translate("menu.window.reset_layout", Local("重置默认布局", "Reset default layout")));
        if (!effectLibrary.GetVisualAncestors().Contains(left) || left.SelectedIndex != 0)
            throw new Exception("Default layout was not restored");
        lower.ClosePanel(0);
        if (timeline.IsEffectivelyVisible) throw new Exception("Close last tab");
        WindowPanel(Labels.Tracks);
        if (!timeline.IsEffectivelyVisible) throw new Exception("Reopen timeline");
        var hiddenHistory = right.FloatPanel(1);
        right.ClosePanel(1);
        if (hiddenHistory.IsVisible) throw new Exception("Close floating panel");
        WindowPanel(Labels.History);
        if (!hiddenHistory.IsVisible) throw new Exception("Reopen floating panel");
        hiddenHistory.Close();
        sequenceViewer.VerifyFpsMenu(true);
        sourceViewer.VerifyFpsMenu(false);
        Console.WriteLine("PANEL_CLOSE_FPS_OK");
        left.Select(0);
        SetLightTheme(true);
        if (left.Background != Panels.Surface || !preferences.Light) throw new Exception("Light theme");
        SetLightTheme(false);
        if (left.Background != Panels.Surface || preferences.Light) throw new Exception("Dark theme");
        WindowPanel(Labels.Nodes);
        WindowPanel(Labels.Translate("menu.window.maximize_panel", Local("最大化面板", "Maximize panel")));
        if (!graphScroll.IsEffectivelyVisible || timeline.IsEffectivelyVisible || left.IsEffectivelyVisible)
            throw new Exception("Maximize node editor");
        SendKey(this, Key.OemTilde, KeyModifiers.None);
        if (!timeline.IsEffectivelyVisible || !left.IsEffectivelyVisible) throw new Exception("Restore panels");
        WindowPanel(Labels.Inspector);
        if (!graphScroll.IsEffectivelyVisible || !inspectorScroll.IsEffectivelyVisible || right.SelectedIndex != 0 || center.SelectedIndex != 1 || !timeline.IsEffectivelyVisible)
            throw new Exception("Inspector and graph tabs");
        ZoomGraph(1.25);
        if (graphScale != 1.25) throw new Exception("Graph zoom");
        ZoomGraph(.8);
        nodeCanvas.Width = 24000;
        ZoomGraph(0);
        if (graphScale * nodeCanvas.Width > graphScroll.Bounds.Width) throw new Exception("Graph fit clipped");
        nodeCanvas.Width = 800;
        ZoomGraph(0);
        WindowPanel(Labels.Timeline);
        WindowPanel(Labels.Tracks);
        WindowPanel(Labels.Properties);
        if (!apply.IsEnabled) throw new Exception("Selection");
        width.Text = "1280";
        try { EnsureApplied(); throw new Exception("Uncommitted draft"); }
        catch (InvalidOperationException) { }
        Apply();
        if (!undoItem.IsEnabled || !undo.IsEnabled || document.Sequences.Single().Width != 1280) throw new Exception("Apply");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (shellBody.Bounds.Width < 1500 || sourceViewer.Bounds.Width >= sequenceViewer.Bounds.Width ||
            !title.IsEffectivelyVisible || timeline.Bounds.Width != shellBody.Bounds.Width)
            throw new Exception($"Workspace layout {shellBody.Bounds} {sourceViewer.Bounds} {sequenceViewer.Bounds} {timeline.Bounds}");
        VerifyDockSplitters();
        timeline.Load(selected, [], new Rational(60, 1));
        if (timeline.CanvasWidth < 60 * 96) throw new Exception("Trailing gap lost");
        VerifyNavigation();
        VerifyEffectLibraryScroll();
        Fill(selected);
        right.Select(4);
        UpdateLayout();
        if (!title.Focus()) throw new Exception("Text focus");
        SendKey(title, Key.Z);
        if (document.Sequences.Single().Width != 1280 || title.Text != Labels.SequenceName)
            throw new Exception("Field undo escaped");
        if (!apply.Focus()) throw new Exception("Command focus");
        SendKey(apply, Key.Z);
        if (document.Sequences.Single().Width != 1920 || width.Text != "1920" || !redo.IsEnabled) throw new Exception("Undo");
        SendKey(apply, Key.Z, KeyModifiers.Control | KeyModifiers.Shift);
        if (width.Text != "1280") throw new Exception("Redo shortcut");
        SendKey(apply, Key.Z);
        SendKey(apply, Key.Y);
        if (width.Text != "1280") throw new Exception("Redo alternate");
        undoItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (width.Text != "1920" || !redoItem.IsEnabled) throw new Exception("Menu undo");
        redoItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (width.Text != "1280") throw new Exception("Menu redo");
        chooseFile = _ => Task.FromResult<string?>(media);
        SendKey(apply, Key.I);
        chooseFile = ChooseFile;
        AppendMedia(document.Sources.Single());
        await Task.WhenAll(sourceViewer.Pending, sequenceViewer.Pending);
        sourceViewer.Seek(1);
        if (sourceViewer.Presented) throw new Exception("Stale frame accepted");
        sequenceViewer.Seek(1);
        await Task.WhenAll(sourceViewer.Pending, sequenceViewer.Pending);
        for (int i = 0; i < 150 && (!sourceViewer.Displayed || !sequenceViewer.Displayed); i++)
            await Task.Delay(40);
        if (!sourceViewer.Displayed || !sequenceViewer.Displayed)
            throw new Exception($"Missing viewer frame {status.Text}");
        if (sourceViewer.Position != 1 || sequenceViewer.Position != 1)
            throw new Exception("Seek did not advance");
        for (int i = 0; i < 40 && (!sourceViewer.Presented || !sequenceViewer.Presented); i++)
        {
            await Task.Delay(50);
            sourceViewer.RequestFeedback();
            sequenceViewer.RequestFeedback();
        }
        if (!sourceViewer.Presented || !sequenceViewer.Presented)
            throw new Exception("Missing KWin feedback");
        bool withAudio = document.Sources.Single().HasAudio;
        string? expectedSignal = App.SdrPreview || withAudio ? "SDR" :
            Environment.GetEnvironmentVariable("OAK_EXPECT_HDR10") == "1" ? "HDR10" : null;
        if (expectedSignal != null &&
            (sourceViewer.PreviewSignal != expectedSignal || sequenceViewer.PreviewSignal != expectedSignal))
            throw new Exception($"Expected {expectedSignal} on both viewers, got {sourceViewer.PreviewSignal} and {sequenceViewer.PreviewSignal}");
        Console.WriteLine("BOTH_VIEWERS_PRESENTED");
        // Wait for frame acquisition before sampling color.
        async Task WaitForEyedropper()
        {
            for (int i = 0; i < 200 && eyedropperPreparation != null; i++) await Task.Delay(10);
            if (eyedropperPreparation != null) throw new Exception("Eyedropper preparation did not finish");
        }
        foreach (var viewer in new[] { sourceViewer, sequenceViewer })
        {
            RgbaColor? sampled = null;
            bool? applied = null;
            BeginEyedropper(() => false, _ => throw new Exception("Inactive picker moved"), _ => { });
            await WaitForEyedropper();
            if (eyedropper != null) throw new Exception("Disabled picker started");
            int sourceReadbacks = sourceViewer.EyedropperSnapshots, sequenceReadbacks = sequenceViewer.EyedropperSnapshots;
            BeginEyedropper(() => true, c => sampled = c, ok => applied = ok);
            await WaitForEyedropper();
            if (eyedropper == null || sourceViewer.EyedropperSnapshots != sourceReadbacks + 1 ||
                sequenceViewer.EyedropperSnapshots != sequenceReadbacks + 1)
                throw new Exception("Paused viewers did not both acquire CPU pick previews");
            BeginEyedropper(() => throw new Exception("Nested eyedropper"), _ => { }, _ => { });
            SendKey(viewer, Key.Right, KeyModifiers.None);
            if (applied != null) throw new Exception("Arrow committed picker");
            SendKey(viewer, Key.Escape, KeyModifiers.None);
            if (applied != false || sampled != null) throw new Exception("Cancel eyedropper");
            BeginEyedropper(() => true, c => sampled = c, ok => applied = ok);
            await WaitForEyedropper();
            using var mouse = new Pointer(99, PointerType.Mouse, true);
            var point = viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2), this)!.Value;
            viewer.RaiseEvent(new PointerEventArgs(PointerMovedEvent, viewer, mouse, this, point, 0,
                new(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
            if (sampled == null || applied != false) throw new Exception("Swatch preview did not stay provisional");
            sampled = null;
            viewer.RaiseEvent(new PointerPressedEventArgs(viewer, mouse, this, point, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            if (applied != true || sampled is not { } pixel || !double.IsFinite(pixel.R))
                throw new Exception("Viewer pixel unavailable");
        }
        Console.WriteLine("VIEWER_PICK_OK");
        if (!withAudio)
        {
            if (!sourceViewer.Focus()) throw new Exception("Source focus");
            SendKey(sourceViewer, Key.I, KeyModifiers.None);
            SendKey(sourceViewer, Key.Right, KeyModifiers.None);
            SendKey(sourceViewer, Key.O, KeyModifiers.None);
            SendKey(sourceViewer, Key.I, KeyModifiers.Shift);
            if (sourceViewer.Position != 1) throw new Exception("Source in");
            SendKey(sourceViewer, Key.O, KeyModifiers.Shift);
            if (sourceViewer.Position != 2 || sequenceViewer.Position != 1) throw new Exception("Source out");
            SendKey(sourceViewer, Key.Space, KeyModifiers.Shift);
            if (transport.Active != sourceViewer || sourceViewer.Position != 1) throw new Exception("Source range");
            SendKey(sourceViewer, Key.K, KeyModifiers.None);
            SendKey(sourceViewer, Key.G, KeyModifiers.None);
            if (sourceViewer.SourceSelection(sourceViewer.Id!.Value, new(30, 1), 30) != null)
                throw new Exception("Source marks not cleared");
            await sourceViewer.Pending;
            var floating = left.FloatPanel(0);
            await Task.Delay(180);
            if (TopLevel.GetTopLevel(sourceViewer) != floating) throw new Exception("Viewer did not float");
            floating.Close();
            await Task.Delay(180);
            if (TopLevel.GetTopLevel(sourceViewer) != this) throw new Exception("Viewer did not dock");
            for (int i = 0; i < 60 && !sourceViewer.Presented; i++)
            {
                sourceViewer.RequestFeedback();
                await Task.Delay(40);
            }
            if (!sourceViewer.Presented) throw new Exception("Missing redocked preview");
            Console.WriteLine("DOCK_OK");
        }
        if (timeline.BlockCount != (withAudio ? 2 : 1) || timeline.FrameAt(3.2) != 1 ||
            Math.Abs(timeline.Head - 3.2) > .01)
            throw new Exception($"Timeline mapping failed {timeline.BlockCount} {timeline.Head}");
        if (Environment.GetEnvironmentVariable("OAK_LAYOUT_CAPTURE") is string capture)
        {
            using var surface = new Avalonia.Media.Imaging.RenderTargetBitmap(new(1600, 900));
            surface.Render(this);
            using var file = new FileStream(capture, FileMode.CreateNew);
            surface.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        await VerifyTransportButtons(sourceViewer, withAudio);
        await VerifyTransportButtons(sequenceViewer, withAudio);
        await VerifyTimelineSpace();
        new ScopeView().VerifySparseHistogram();
        for (int mode = 1; mode <= 3; mode++)
        {
            sequenceViewer.SelectView(mode);
            await sequenceViewer.Pending;
            // Scopes sample the active image, excluding letterboxing at every DPI.
            if (sequenceViewer.ScopeSamples != sequenceViewer.PreviewSamples || sequenceViewer.ScopeSamples < 427 * 360 || sequenceViewer.Position != 1)
                throw new Exception($"Scope {mode} samples={sequenceViewer.ScopeSamples} {status.Text}");
        }
        sequenceViewer.SelectView(0);
        await sequenceViewer.Pending;
        for (int i = 0; i < 60 && !sequenceViewer.Presented; i++)
        {
            await Task.Delay(50);
            sequenceViewer.RequestFeedback();
        }
        if (!sequenceViewer.Presented) throw new Exception("Missing video after scopes");
        Console.WriteLine("SCOPES_OK");
        timeline.Zoom(2);
        if (Math.Abs(timeline.Head - 6.4) > .01 || timeline.FrameAt(6.4) != 1)
            throw new Exception("Zoom changed frame mapping");
        timeline.Zoom(.5);
        left.Select(1);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (!rows.IsEffectivelyVisible || sourceViewer.IsEffectivelyVisible) throw new Exception("Project tab");
        gridMode.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        for (int i = 0; i < 100 && posters.Single().Image.Source == null; i++) await Task.Delay(30);
        if (rows is not WrapPanel || posters.Single().Image.Source == null || mediaActions.Children.Count != 3)
            throw new Exception("Project thumbnail or selection");
        VerifyBrowserReuse();
        mediaSearch.Text = "no matching media";
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (rows.Children.Count != 0 || posters.Count != 0) throw new Exception("Project filter");
        SendKey(mediaSearch, Key.Escape, KeyModifiers.None);
        if (!string.IsNullOrEmpty(mediaSearch.Text)) throw new Exception("Media search escape");
        listMode.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (mediaSelection.Count != 0) throw new Exception("Filtered media remained a drag target");
        SelectAllMedia(true);
        if (rows is not StackPanel || mediaButtons.Count != 1 || mediaActions.Children.Count != 3)
            throw new Exception("Project list selection");
        Console.WriteLine("MEDIA_BROWSER_OK");
        left.Select(0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (rows.IsEffectivelyVisible || !sourceViewer.IsEffectivelyVisible) throw new Exception("Source tab");
        if (withAudio)
            await VerifyPlayback(Path.ChangeExtension(media, ".wav"));
        else
        {
            sourceViewer.ClickPlay();
            await transport.Completion.WaitAsync(TimeSpan.FromSeconds(4));
            if (sourceViewer.Position != 2 || transport.Active != null) throw new Exception("Silent clip playback");
            sourceViewer.LoopPlayback = true;
            long tag = sourceViewer.RequestedTag;
            sourceViewer.PlayRange(0, 2);
            for (int i = 0; i < 100 && sourceViewer.RequestedTag < tag + 4; i++) await Task.Delay(20);
            if (sourceViewer.RequestedTag < tag + 4 || transport.Active != sourceViewer)
                throw new Exception("Loop did not restart");
            sourceViewer.LoopPlayback = false;
            await transport.Completion.WaitAsync(TimeSpan.FromSeconds(4));
            if (sourceViewer.Position != 1) throw new Exception("Loop escaped range");
            sourceViewer.Seek(2);
            sourceViewer.ClickPlay();
            if (sourceViewer.Position != 0) throw new Exception("Silent clip replay");
            await transport.Completion.WaitAsync(TimeSpan.FromSeconds(4));
        }
        if (!document.Flush()) throw new Exception("Flush");
        string path = Path.Combine(recovery, $"测试-{Guid.NewGuid():N}.ove");
        try
        {
            chooseFile = _ => Task.FromResult<string?>(path);
            SendKey(apply, Key.S, KeyModifiers.Control | KeyModifiers.Shift);
            title.Text = "Saved from keyboard";
            Apply();
            bool prompted = false;
            chooseFile = _ => { prompted = true; return Task.FromResult<string?>(null); };
            SendKey(apply, Key.S);
            chooseFile = ChooseFile;
            if (prompted || document.SavedPath != path || status.Text?.Contains(path) != true)
                throw new Exception("Ctrl+S did not save the active copy");
            var priorLaunch = launchProject;
            string[]? reopened = null;
            launchProject = (start, _) => reopened = start.ArgumentList.ToArray();
            OpenRecent(path);
            launchProject = priorLaunch;
            if (reopened == null) throw new Exception("Recent project launch");
            ExpectLaunch(reopened, "--open-ove", path);
            EditProjectSettings();
            var propertiesDialog = OwnedWindows.Single(w => w.Title == Local("项目属性", "Project properties"));
            propertiesDialog.UpdateLayout();
            if (!propertiesDialog.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.Text == path))
                throw new Exception("No project path");
            propertiesDialog.Close();
            timeline.Zoom(8, 0);
            for (int i = 0; i < 120 && timeline.Thumbnails.Drawn == 0; i++) await Task.Delay(25);
            if (timeline.Thumbnails.Drawn == 0) throw new Exception("No thumbnail before color change");
            SetShortcuts(ShortcutFile.Parse("projectproperties\talt-f8"));
            SendKey(title, Key.F8, KeyModifiers.Alt);
            SetShortcuts(new());
            var settingsDialog = OwnedWindows.Single(w => w.Title == Local("项目属性", "Project properties"));
            settingsDialog.UpdateLayout();
            var boxes = new[] { "gamut", "transfer", "cache" }.Select(name =>
                settingsDialog.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == name)).ToArray();
            if (!settingsDialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "ACEScg")) throw new Exception("Project settings controls");
            var before = document.Settings;
            boxes[0].SelectedIndex = 1;
            boxes[2].SelectedIndex = 2;
            var confirm = settingsDialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault);
            // Confirm the active UI prompt.
            void Confirm() => confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Confirm();
            if (!settingsDialog.IsVisible || document.Settings != before) throw new Exception("Invalid cache accepted");
            boxes[2].SelectedIndex = 0;
            while (document.PreviewPending) await Task.Delay(20);
            int generated = timeline.Thumbnails.Generated;
            Confirm();
            if (settingsDialog.IsVisible || document.Settings.Working != "acescg" || document.Settings.Gamut != "displayp3")
                throw new Exception($"Cannot apply properties {document.Settings}");
            for (int i = 0; i < 120 && timeline.Thumbnails.Generated == generated; i++) await Task.Delay(25);
            if (timeline.Thumbnails.Generated == generated) throw new Exception("Stale thumbnail after project color change");
            while (document.PreviewPending) await Task.Delay(20);
            document.ApplySettings(before);
            timeline.Zoom(.125, 0);
            using var copy = EditorSession.RestoreOve(File.ReadAllBytes(path));
            using var restored = RecoveryJournal.Recover(recovery, document.Id);
            if (copy.VideoSequences().Single().Name != "Saved from keyboard" || !copy.FootagePaths().Contains(media) || copy.VideoSequences().Single().Width != 1280 || restored.VideoSequences().Single().Width != 1280)
                throw new Exception("Restore");
        }
        finally { File.Delete(path); }
        title.SelectAll();
        title.SelectedText = "序列 A";
        Apply();
        title.Text = "关窗前";
        Create();
        long position = EditHistory.Position;
        right.Select(4);
        UpdateLayout();
        if (!title.Focus()) throw new Exception("Second sequence focus");
        SendKey(title, Key.Z);
        if (title.Text != "关窗前" || EditHistory.Position != position ||
            !document.Sequences.Any(seq => seq.Name == "序列 A"))
            throw new Exception("Text history crossed sequences");
        if (withAudio)
        {
            await Task.Delay(350);
            sourceViewer.Seek(0);
            sourceViewer.ClickPlay();
            for (int i = 0; i < 150 && sourceViewer.Position < 5; i++) await Task.Delay(20);
            if (sourceViewer.Position < 5 || transport.Active != sourceViewer || transport.Queued <= 0)
                throw new Exception("Expected active output at close");
            Console.WriteLine($"CLOSE_FRAME={transport.ClockFrame}");
        }
    }

    /// <summary>Exercise playback and its end conditions.</summary>
    private async Task VerifyPlayback(string wave)
    {
        sourceViewer.Seek(0);
        sourceViewer.ClickPlay();
        for (int i = 0; i < 150 && sourceViewer.Position < 5; i++) await Task.Delay(20);
        if (meter.Levels.Left is not (> -23 and < -20) || meter.Levels.Right is not (> -23 and < -20))
            throw new Exception($"Source stereo meter {meter.Levels}");
        if (sourceViewer.Position < 5 || transport.Active != sourceViewer)
            throw new Exception($"Source playback failed {status.Text}");
        sourceViewer.ClickPlay();
        long paused = sourceViewer.Position;
        await Task.Delay(350);
        if (transport.Active != null || transport.Queued != 0 || sourceViewer.Position != paused || meter.Levels != StereoPeaks.Silence)
            throw new Exception("Pause did not clear output");
        sourceViewer.ClickPlay();
        for (int i = 0; i < 150 && sourceViewer.Position <= paused; i++) await Task.Delay(20);
        if (transport.Queued <= 0 || sourceViewer.Position <= paused) throw new Exception("Resume failed");
        sequenceViewer.SelectView(2);
        await sequenceViewer.Pending;
        if (sequenceViewer.ScopeSamples == 0 || transport.Active != sourceViewer || transport.Queued <= 0)
            throw new Exception("Scope switch stopped unrelated audio");
        sequenceViewer.SelectView(0);
        await sequenceViewer.Pending;
        left.Select(1);
        if (transport.Active != null || transport.Queued != 0) throw new Exception("Hidden viewer still playing");
        left.Select(0);
        sequenceViewer.Seek(0);
        sequenceViewer.ClickPlay();
        if (transport.Active != sequenceViewer) throw new Exception("Switch did not take ownership");
        var frames = new Dictionary<long, long>();
        var feedback = new HashSet<long>();
        long lag = 0;
        bool sequenceLevels = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!transport.Completion.IsCompleted)
        {
            sequenceLevels |= meter.Levels.Left > -23 && meter.Levels.Right > -23;
            frames[sequenceViewer.RequestedTag] = sequenceViewer.Position;
            long tag = sequenceViewer.PresentedTag;
            if (frames.TryGetValue(tag, out long shown) && feedback.Add(tag))
                lag = Math.Max(lag, Math.Abs(transport.ClockFrame - shown));
            await Task.Delay(5, deadline.Token);
        }
        await transport.Completion;
        await sequenceViewer.Pending;
        Console.WriteLine($"AV_FEEDBACK distinct={feedback.Count} max_observed_lag_frames={lag}");
        if (!sequenceLevels || meter.Levels != StereoPeaks.Silence) throw new Exception("Program level meter");
        if (feedback.Count < 20 || lag > 5) throw new Exception("Sequence did not follow audio clock");
        if (transport.Queued != 0 || transport.Active != null || sequenceViewer.Position != 29)
            throw new Exception($"Program playback failed {status.Text}, frame {sequenceViewer.Position}");
        long lastFrame = sequenceViewer.Position;
        sequenceViewer.PlayRange(4, 10);
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(4));
        if (sequenceViewer.Position != 9 || transport.Queued != 0 || transport.Active != null)
            throw new Exception("Marked audio range");
        {
            SelectPage("effects");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Task.Run(() =>
            {
                using var lease = new PreviewDevice(timeout.Token);
                lease.Device.Stop();
            });
            SelectPage("edit");
        }
        sequenceViewer.Seek(lastFrame);
        var target = timeline.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .Single(b => b.Content as string == "V1");
        if (!target.Focus()) throw new Exception("No target focus");
        target.IsChecked = true;
        target.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!timeline.Targets.Contains(document.Tracks(selected!.Value.Id).First(t => t.Media == TrackMedia.Video && t.Index == 0).Id)) throw new Exception("Track target not enabled");
        sequenceViewer.Seek(12);
        await sequenceViewer.Pending;
        sequenceViewer.ResumeAt(12, 19200);
        // Simulate the last visual tick lagging the output clock by one frame.
        sequenceViewer.Tick(11);
        if (sequenceViewer.Position != 11 || transport.ClockFrame != 12)
            throw new Exception("Playback split fixture failed to create frame lag");
        SendKey(target, Key.K);
        var cuts = document.Tracks(selected!.Value.Id).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        var audioCuts = document.Tracks(selected.Value.Id).Single(t => t.Media == TrackMedia.Audio && t.Index == 0);
        if (transport.Active != null || timeline.BlockCount != 4 || sequenceViewer.Position != 12 ||
            audioCuts.Blocks.Count != 2 || FrameTime.Count(audioCuts.Blocks[1].Start, selected.Value.FrameRate) != 12 ||
            cuts.Blocks.Count != 2 || FrameTime.Count(cuts.Blocks[1].Start, selected.Value.FrameRate) != 12)
            throw new Exception($"Playback cut {status.Text}, frame={sequenceViewer.Position} video={cuts.Blocks.Count} audio={audioCuts.Blocks.Count}");
        undo.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        // Resume with just 10 ms of tone left. No full meter window can complete.
        var held = new System.Diagnostics.Stopwatch();
        // Check progress near the end of playback.
        void OnTail(StereoPeaks peaks)
        {
            if (peaks.Left > -23 && peaks.Right > -23) held.Start();
            else held.Stop();
        }
        transport.LevelsChanged += OnTail;
        sourceViewer.ResumeAt(29, 47520);
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        transport.LevelsChanged -= OnTail;
        if (held.ElapsedMilliseconds < 20 || held.IsRunning || meter.Levels != StereoPeaks.Silence)
            throw new Exception($"Lost final meter window {held.ElapsedMilliseconds} ms");
        Console.WriteLine($"METER_TAIL_MS={held.ElapsedMilliseconds}");
        FileAction(Operation.Import, wave);
        var audio = document.Sources.Single(item => item.Path == wave);
        if (!audio.HasAudio || audio.Width != 0 || sourceViewer.Id != audio.Id)
            throw new Exception("Audio-only import failed");
        sourceViewer.ClickPlay();
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        if (transport.Queued != 0 || transport.Active != null || sourceViewer.Position != 29)
            throw new Exception($"Audio-only playback failed {status.Text}");
        await Task.Delay(350);
        sourceViewer.ClickPlay();
        for (int i = 0; i < 150 && sourceViewer.Position < 5; i++) await Task.Delay(20);
        if (transport.Queued <= 0 || sourceViewer.Position < 5) throw new Exception("WAV restart failed");
        sequenceViewer.Seek(0);
        sequenceViewer.ClickPlay();
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        if (sequenceViewer.Position != 29) throw new Exception("WAV to sequence switch failed");
        AppendMedia(audio);
        if (sequenceViewer.Position != 30 || FrameTime.Count(document.Length(selected!.Value.Id), selected.Value.FrameRate) != 60)
            throw new Exception("Audio-only append failed");
        await sequenceViewer.Pending;
        Console.WriteLine($"PLAYBACK_OK paused={paused} last={lastFrame}");
    }

    /// <summary>Exercise editing input through the workspace.</summary>
    internal async Task VerifyInput()
    {
        WindowState = WindowState.FullScreen;
        Begin(EditorSession.Create());
        width.Text = "64";
        height.Text = "32";
        Create();
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!);
        AppendMedia(document.Sources.Single());
        for (int i = 0; i < 4; i++) AddTrack(TrackMedia.Audio);
        await sequenceViewer.Pending;
        for (int i = 0; i < 120 && (Bounds.Width != 1600 || Bounds.Height != 1000 || !IsActive); i++)
            await Task.Delay(25);
        if (Bounds.Width != 1600 || Bounds.Height != 1000 || !IsActive)
            throw new Exception($"Expected focused virtual output {Bounds} active={IsActive}");
        // Wait for the compositor to acknowledge the fullscreen content before
        // mapping window coordinates to the private virtual output.
        for (int i = 0; i < 100 && !sequenceViewer.Presented; i++)
        {
            await Task.Delay(40);
            sequenceViewer.RequestFeedback();
        }
        if (!sequenceViewer.Presented) throw new Exception("Input fixture not presented");
        await Task.Delay(200);
        var scroll = timeline.DropSurface.GetVisualAncestors().OfType<ScrollViewer>().First();
        // Advance the fixture to the next interaction.
        async Task Step(string command, Control control, Point offset, Func<bool> done)
        {
            UpdateLayout();
            var p = control.TranslatePoint(offset, this) ?? throw new Exception("Detached control");
            if (command == "graph-drop" ||
                control is Button && command is not ("drop" or "escape" or "overwrite" or "trim-drop" or "trim-end"))
            {
                // Layout can already reflect the new clip positions while the compositor's
                // input scene still targets the previous batch after undo or scrolling.
                // Check prerequisites for the next input.
                bool Ready() => this.InputHitTest(p) is Visual hit &&
                    (hit == control || hit.GetVisualAncestors().Contains(control));
                for (int i = 0; i < 120 && !Ready(); i++) await Task.Delay(20);
                if (!Ready()) throw new Exception($"Input target not ready {command} {this.InputHitTest(p)}");
            }
            Console.WriteLine($"INPUT {command} {p.X:0} {p.Y:0}");
            for (int i = 0; i < 150 && !done(); i++) await Task.Delay(20);
            if (!done()) throw new Exception($"Missing Wayland input {command} at {p} {status.Text} " +
                $"frame={sequenceViewer.Position} blocks={timeline.BlockCount} scroll={scroll.Offset}");
        }
        var target = timeline.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .Single(b => b.Content as string == "A1");
        var seq = selected!.Value;
        // Get the first lane of the requested media kind.
        TimelineTrack First(TrackMedia kind) => document.Tracks(seq.Id).Single(t => t.Media == kind && t.Index == 0);
        var video = First(TrackMedia.Video);
        var audio = First(TrackMedia.Audio);
        await Step("target", target, new(20, 12), () => timeline.Targets.Contains(video.Id) && !timeline.Targets.Contains(audio.Id));
        var lanes = (Canvas)scroll.Content!;
        await Step("ruler", lanes, new(34, 12), () => sequenceViewer.Position == 10);
        await Step("cut", scroll, new(200, 15), () => timeline.BlockCount == 3);
        var cut = First(TrackMedia.Video).Blocks;
        var point = SequenceTime(seq, 10);
        if (cut.Count != 2 || cut[0].Id != video.Blocks.Single().Id ||
            cut[0].End.Numerator * point.Denominator != point.Numerator * cut[0].End.Denominator ||
            !cut[1].Start.Equals(cut[0].End) || !First(TrackMedia.Audio).Blocks.SequenceEqual(audio.Blocks))
            throw new Exception("Wrong track or split frame");
        await Step("wheel", scroll, new(200, 15), () => scroll.Offset.X > timeline.Head && scroll.Offset.Y == 0);
        double horizontal = scroll.Offset.X;
        await Step("vertical", scroll, new(200, 15), () => scroll.Offset.Y > 0 && scroll.Offset.X == horizontal);
        await Step("undo", scroll, new(200, 15), () => timeline.BlockCount == 2);
        if (!First(TrackMedia.Video).Blocks.SequenceEqual(video.Blocks) ||
            !First(TrackMedia.Audio).Blocks.SequenceEqual(audio.Blocks))
            throw new Exception("Undo did not restore clip identities");
        if (sequenceViewer.Position != 10 || !timeline.Targets.Contains(document.Tracks(selected!.Value.Id).First(t => t.Media == TrackMedia.Video && t.Index == 0).Id))
            throw new Exception("Input changed the playhead or targets");
        scroll.Offset = default;
        AppendMedia(document.Sources.Single());
        await sequenceViewer.Pending;
        UpdateLayout();
        var originals = First(TrackMedia.Video).Blocks;
        var pair = First(TrackMedia.Audio).Blocks;
        var clips = lanes.Children.OfType<Button>().OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).Take(2).ToArray();
        long selectionFrame = sequenceViewer.Position;
        await Step("select", clips[0], new(15, 14), () => timeline.SelectedClipCount == 2);
        if (timeline.PrimaryClip != originals[0].Id || clips[0].BorderThickness.Left <= 2)
            throw new Exception("Primary clip not distinct from its linked partner");
        await Step("extend", clips[1], new(15, 14), () => timeline.SelectedClipCount == 4);
        var position = EditHistory.Position;
        if (sequenceViewer.Position != selectionFrame) throw new Exception("Selection moved the playhead");
        await Step("delete", clips[1], new(15, 14), () => EditHistory.Position == position + 1);
        if (timeline.SelectedClipCount != 0 || document.Tracks(seq.Id).Any(t => t.Blocks.Any(b => b.IsClip)))
            throw new Exception("Delete did not lift the linked selection");
        await Step("undelete", lanes, new(200, 12), () => EditHistory.Position == position);
        if (!First(TrackMedia.Video).Blocks.SequenceEqual(originals) ||
            !First(TrackMedia.Audio).Blocks.SequenceEqual(pair)) throw new Exception("Delete undo failed");
        UpdateLayout();
        clips = lanes.Children.OfType<Button>().OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).Take(2).ToArray();
        await Step("reselect", clips[0], new(15, 14), () => timeline.SelectedClipCount == 2);
        await Step("reextend", clips[1], new(15, 14), () => timeline.SelectedClipCount == 4);
        timeline.SelectClips(false);
        selectionFrame = sequenceViewer.Position;
        await Step("box-start", lanes, new(230, Canvas.GetTop(clips[0]) + 8), () => timeline.PreviewCount == 1);
        await Step("box-end", lanes, new(12, Canvas.GetTop(clips[0]) + 32), () => timeline.SelectedClipCount == 4);
        if (sequenceViewer.Position != selectionFrame) throw new Exception("Box moved playhead");
        await Step("drag", clips[1], new(15, 14), () => timeline.PreviewCount == 4);
        if (EditHistory.Position != position) throw new Exception("Drag changed the model before release");
        await Step("drop", clips[1], new(63, 14), () => EditHistory.Position == position + 1);
        var moved = First(TrackMedia.Video).Blocks;
        var linked = First(TrackMedia.Audio).Blocks;
        if (scroll.Offset.X != 0 || timeline.PreviewCount != 0 || moved.Count != 2 || linked.Count != 2 ||
            FrameTime.Count(moved[0].Start, seq.FrameRate) != 15 ||
            FrameTime.Count(moved[1].Start, seq.FrameRate) != 45 ||
            !linked.Select(b => b.Start).SequenceEqual(moved.Select(b => b.Start)))
            throw new Exception($"Group drop {string.Join(",", moved.Select(b => FrameTime.Count(b.Start, seq.FrameRate)))}");
        await Step("restore", lanes, new(200, 12), () => EditHistory.Position == position);
        if (!First(TrackMedia.Video).Blocks.SequenceEqual(originals) ||
            !First(TrackMedia.Audio).Blocks.SequenceEqual(pair)) throw new Exception("Group undo did not restore clips");
        UpdateLayout();
        clips = lanes.Children.OfType<Button>().OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).Take(2).ToArray();
        await Step("cancel-drag", clips[1], new(15, 14), () => timeline.PreviewCount == 4);
        await Step("escape", clips[1], new(63, 14), () => timeline.PreviewCount == 0);
        if (EditHistory.Position != position) throw new Exception("Escape mutated the timeline");
        await Step("single", clips[1], new(15, 14), () => timeline.SelectedClipCount == 2);
        await Step("overlap", clips[0], new(15, 14), () => timeline.PreviewCount == 2);
        await Step("overwrite", clips[0], new(63, 14), () => timeline.PreviewCount == 0 && EditHistory.Position == position + 1);
        foreach (var kind in new[] { TrackMedia.Video, TrackMedia.Audio })
            if (First(kind).Blocks.Count != 2 || FrameTime.Count(First(kind).Blocks[1].Start, seq.FrameRate) != 45)
                throw new Exception("Overlap did not preserve tail");
        Change(() => document.Undo());
        UpdateLayout();
        clips = lanes.Children.OfType<Button>().OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).Take(2).ToArray();
        await Step("trim-head", clips[0], new(3, 14), () => timeline.PreviewCount == 2);
        if (EditHistory.Position != position) throw new Exception("Trim published before release");
        await Step("trim-drop", clips[0], new(51, 14), () => EditHistory.Position == position + 1);
        var trimmed = First(TrackMedia.Video).Blocks[0];
        var sound = First(TrackMedia.Audio).Blocks[0];
        if (FrameTime.Count(trimmed.Start, seq.FrameRate) != 15 || !trimmed.End.Equals(originals[0].End) ||
            !sound.Start.Equals(trimmed.Start) || !sound.End.Equals(pair[0].End) ||
            !trimmed.Video!.Value.MediaIn.Equals(trimmed.Start) || Math.Abs(sound.Audio!.MediaIn - .5) > 1e-8)
            throw new Exception("Incorrect linked head trim");
        await Step("trim-undo", lanes, new(200, 12), () => EditHistory.Position == position);
        if (!First(TrackMedia.Video).Blocks.SequenceEqual(originals) ||
            !First(TrackMedia.Audio).Blocks.SequenceEqual(pair)) throw new Exception("Trim undo");
        UpdateLayout();
        clips = lanes.Children.OfType<Button>().OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).Take(2).ToArray();
        var right = clips[1].Width - 3;
        await Step("trim-tail", clips[1], new(right, 14), () => timeline.PreviewCount == 2);
        await Step("trim-end", clips[1], new(right - 32, 14), () => EditHistory.Position == position + 1);
        trimmed = First(TrackMedia.Video).Blocks[1];
        sound = First(TrackMedia.Audio).Blocks[1];
        if (FrameTime.Count(trimmed.End, seq.FrameRate) != FrameTime.Count(originals[1].End, seq.FrameRate) - 10 ||
            !sound.End.Equals(trimmed.End) || !sound.Start.Equals(pair[1].Start) ||
            !trimmed.Start.Equals(originals[1].Start) || !trimmed.Video!.Value.MediaIn.Equals(originals[1].Video!.Value.MediaIn) ||
            sound.Audio!.MediaIn != pair[1].Audio!.MediaIn) throw new Exception("Incorrect linked tail trim");
        await Step("tail-undo", lanes, new(200, 12), () => EditHistory.Position == position);
        if (!First(TrackMedia.Video).Blocks.SequenceEqual(originals) ||
            !First(TrackMedia.Audio).Blocks.SequenceEqual(pair)) throw new Exception("Tail undo");
        left.Select(3);
        this.right.Select(0);
        var opacity = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.olivevideoeditor.Olive.opacity"));
        UpdateLayout();
        var category = videoGroups.Single(g => g.Items.Contains(opacity));
        category.Header.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (opacity.IsVisible) throw new Exception("Effect group collapse");
        effectSearch.Text = category.Label;
        FilterEffects();
        if (!opacity.IsVisible || category.Header.IsEnabled) throw new Exception("Effect group search");
        effectSearch.Text = "";
        FilterEffects();
        if (opacity.IsVisible) throw new Exception("Lost collapsed group");
        category.Header.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        opacity.BringIntoView();
        await Task.Delay(220);
        // Starting a native drag releases the button capture before the next
        // layout pass, so IsPressed alone can miss a successful press.
        int releases = 0;
        // Count capture losses during simulated pointer gestures.
        void Released(object? sender, PointerCaptureLostEventArgs e) => releases++;
        opacity.PointerCaptureLost += Released;
        await Step("effect-drag", opacity, new(12, 12), () => releases == 1);
        // Give the destination its own Wayland surface. Fullscreen makes the
        // virtual output coordinates deterministic without global window positions.
        var detached = this.right.FloatPanel(0);
        detached.WindowState = WindowState.FullScreen;
        for (int i = 0; i < 100 && (detached.Bounds.Size != Bounds.Size || !detached.IsActive); i++)
            await Task.Delay(20);
        if (detached.Bounds.Size != Bounds.Size || TopLevel.GetTopLevel(inspectorScroll) != detached)
            throw new Exception("Detached inspector did not cover the virtual output");
        await Task.Delay(180);
        Console.WriteLine("INPUT effect-drop 800 500");
        for (int i = 0; i < 150 && graph?.Effects.Count != 1; i++) await Task.Delay(20);
        if (graph?.Effects.Count != 1) throw new Exception($"Detached effect drop failed {status.Text}");
        await Task.Delay(250);
        detached.Close();
        Activate();
        for (int i = 0; i < 100 && !IsActive; i++) await Task.Delay(20);
        await Task.Delay(180);
        center.Select(1);
        await Task.Delay(180);
        await Step("graph-drag", opacity, new(12, 12), () => releases >= 2);
        opacity.PointerCaptureLost -= Released;
        await Step("graph-drop", graphScroll, new(120, 120), () => graph?.Effects.Count == 2);
        var edited = graph!.Effects[1];
        var collapse = effectStack.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, edited));
        collapse.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (parameterTargets[edited].IsEffectivelyVisible) throw new Exception("Inspector collapse");
        var jump = nodeCanvas.Children.OfType<Button>().Last(b => Equals(ToolTip.GetTip(b), Labels.EditParameters));
        this.right.Select(1);
        await Step("parameter-jump", jump, new(15, 12), () =>
            parameterTargets[edited].IsEffectivelyVisible && parameterTargets[edited].IsFocused);
        // Read the current opacity for comparison.
        EffectParameter Opacity() => document.Parameters(graph!, edited).Single(p => p.Id == "opacity_in");
        // Locate a parameter action in the inspector.
        Button ParameterButton(string hint) => effectStack.GetVisualDescendants().OfType<Button>()
            .Last(b => Equals(ToolTip.GetTip(b), hint));
        // Activate the requested control.
        void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (effectStack.GetVisualDescendants().OfType<Button>().Any(b => Equals(ToolTip.GetTip(b), Labels.Apply)))
            throw new Exception("Video parameter Apply remains");
        var opacityBox = (TextBox)parameterTargets[edited];
        long parameterHistory = EditHistory.Position, beforeInvalid = document.Revision;
        opacityBox.Text = "NaN";
        SendKey(opacityBox, Key.Enter, KeyModifiers.None);
        if (Opacity().Value != "1" || EditHistory.Position != parameterHistory || document.Revision != beforeInvalid) throw new Exception("Accepted NaN");
        opacityBox.Text = "0.4";
        SendKey(opacityBox, Key.Enter, KeyModifiers.None);
        UpdateLayout();
        if (Opacity().Value != "0.4" || EditHistory.Position != parameterHistory + 1)
            throw new Exception($"Commit opacity {status.Text}");
        var keyEditor = (Grid)ParameterButton(Labels.SetKey).Parent!;
        if (keyEditor.IsVisible) throw new Exception("Empty key editor expanded");
        var reveal = ((StackPanel)keyEditor.Parent!).GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Last();
        reveal.IsChecked = true;
        UpdateLayout();
        if (!keyEditor.IsVisible || keyEditor.Children.OfType<TextBlock>().Count(t => !string.IsNullOrEmpty(t.Text)) != 2 ||
            keyEditor.Children.OfType<TextBox>().Single().Text != "0")
            throw new Exception("Missing keyframe labels or incorrect default time");
        var animatedClip = document.Tracks(seq.Id).SelectMany(t => t.Blocks).Single(b => b.Id == graph!.Clip);
        sequenceViewer.Seek(Oak.Application.FrameTime.Count(animatedClip.Start, seq.FrameRate));
        var keyTime = document.KeyframeTime(seq.Id, graph!.Clip, SequenceTime(seq, sequenceViewer.Position), true);
        keyEditor.Children.OfType<TextBox>().Single().Text = KeyTime.Format(keyTime);
        keyEditor.Children.OfType<ComboBox>().Single().SelectedIndex = (int)CurveMode.Bezier;
        Click(ParameterButton(Labels.SetKey));
        UpdateLayout();
        if (Opacity().Keys.Single().Value != "0.4" || !Opacity().Keys.Single().Time.Equals(keyTime))
            throw new Exception("Write key");
        long keyedRevision = document.Revision, keyedHistory = EditHistory.Position;
        var keyedBox = (TextBox)parameterTargets[edited];
        keyedBox.Text = "0.5";
        SendKey(keyedBox, Key.Enter, KeyModifiers.None);
        UpdateLayout();
        if (Opacity().Keys.Single() is not { Value: "0.5", Mode: CurveMode.Bezier } keyed ||
            !keyed.Time.Equals(keyTime) || document.Revision != keyedRevision + 1 || EditHistory.Position != keyedHistory + 1)
            throw new Exception($"Manual write on keyed parameter: {status.Text}");
        Click(undo);
        UpdateLayout();
        if (Opacity().Keys.Single().Value != "0.4" || ((TextBox)parameterTargets[edited]).Text != "0.4")
            throw new Exception("Keyed manual input undo or inspector sync");
        Click(redo);
        UpdateLayout();
        if (Opacity().Keys.Single().Value != "0.5") throw new Exception("Keyed manual input redo");
        Click(ParameterButton(Labels.DeleteKey));
        UpdateLayout();
        if (Opacity().Keys.Count != 0) throw new Exception("Delete key");
        var opacitySlider = ((Grid)parameterTargets[edited].Parent!).Children.OfType<Slider>().Single();
        long beforeDrag = EditHistory.Position, beforeGesture = document.Revision;
        using (var drag = new Pointer(98, PointerType.Mouse, true))
        {
            var origin = opacitySlider.TranslatePoint(new Point(80, 10), this)!.Value;
            opacitySlider.RaiseEvent(new PointerPressedEventArgs(opacitySlider, drag, this, origin, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            opacitySlider.Value = .5;
            opacitySlider.Value = .625;
            if (document.Revision != beforeGesture) throw new Exception("Parameter drag saved intermediate steps");
            opacitySlider.RaiseEvent(new PointerReleasedEventArgs(opacitySlider, drag, this, origin, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        }
        UpdateLayout();
        if (Opacity().Value != "0.625" || EditHistory.Position != beforeDrag + 1 || document.Revision != beforeGesture + 1)
            throw new Exception($"Parameter drag did not commit one edit: {status.Text}");
        Click(undo);
        UpdateLayout();
        if (Opacity().Value != "0.4") throw new Exception("Parameter drag undo");
        Console.WriteLine("PARAMETER_GESTURE_OK");
        var wire = graph!.Edges.Single(e => e.To == graph.Clip);
        var ids = graph.Nodes.Select(n => n.Id).Order().ToArray();
        // Resolve a graph port for simulated wiring.
        Button Port(object tag) => nodeCanvas.Children.OfType<Button>().Single(b => Equals(b.Tag, tag));
        ZoomGraph(0);
        await Task.Delay(160);
        if (wire.Input == "texin" && !Equals(Port((wire.To, wire.Input)).Content,
            "◀ " + Labels.Translate("node.category.input", Local("输入", "Input"))))
            throw new Exception("Graph input label");
        var outputTitle = nodeCanvas.Children.OfType<TextBlock>().Single(t => Equals(t.Tag, ("node-title", graph.Clip)));
        if (outputTitle.Text != Labels.Translate("node.category.output", Local("输出", "Output")))
            throw new Exception("Graph output title");
        await Step("node-start", Port(("parameters", edited)), new(14, 10), () => graphMoved && gesture != null);
        await Step("node-end", graphScroll, new(415, 399), () => gesture == null);
        if (!nodePositions.ContainsKey((graph.Clip, edited)) || !graph.Edges.Contains(wire))
            throw new Exception("Moving a node changed graph topology");
        ZoomGraph(0);
        await Task.Delay(160);
        await Step("wire-cut", Port(wire), new(12, 12), () => !graph!.Edges.Contains(wire));
        if (!graph.Nodes.Select(n => n.Id).Order().SequenceEqual(ids)) throw new Exception("Lost detached nodes");
        if (!graph.OffStack.Contains(edited) || !effectStack.Children.OfType<TextBlock>().Any(t => t.Text == Labels.OffStack))
            throw new Exception("Detached inspector");
        this.right.Select(1);
        Click(Port(("parameters", edited)));
        UpdateLayout();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (parameterTargets[edited] is not TextBox box || !box.IsFocused || !box.IsEffectivelyVisible)
            throw new Exception("Detached parameter jump");
        box.Text = "0.65";
        SendKey(box, Key.Enter, KeyModifiers.None);
        UpdateLayout();
        if (Opacity().Value != "0.65" || graph.Edges.Contains(wire))
            throw new Exception("Detached inspector edit");
        ZoomGraph(0);
        await Task.Delay(160);
        await Step("wire-output", Port(wire.From), new(12, 12), () => gesture is { Wiring: true } && graphMoved);
        await Step("wire-input", Port((wire.To, wire.Input)), new(12, 12), () => graph!.Edges.Contains(wire));
        if (graph.OffStack.Contains(edited) || Opacity().Value != "0.65") throw new Exception("Reconnect lost parameter");
        await Step("wire-undo", graphScroll, new(20, 20), () => !graph!.Edges.Contains(wire));
        foreach (string type in new[] { EditorSession.Dissolve, EditorSession.KeyMix })
        {
            Click(Port(type));
            ulong mix = graph!.Nodes.Single(n => n.Type == type).Id;
            Click(Port(wire.From));
            Click(Port((mix, "blend_in")));
            var branch = graph!.Edges.Single(e => e.To == mix && e.Input == "blend_in");
            if (Port(("remove", mix)).IsEnabled) throw new Exception("Connected mixer removable");
            Click(Port(branch));
            if (!Port(("remove", mix)).IsEnabled) throw new Exception("Mixer still connected");
            Click(Port(("remove", mix)));
            if (graph!.Nodes.Any(n => n.Id == mix)) throw new Exception("Mixer still present");
        }
        // Exercise a real compositor drag. Both files must survive the press
        // on a selected tile and arrive in browser order in a single edit.
        center.Select(0);
        left.Select(1);
        var second = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!)!, "blue.mkv");
        FileAction(Operation.Import, second);
        SetBrowser(true);
        SelectAllMedia(false);
        UpdateLayout();
        await Task.Delay(250);
        var surface = (Grid)mediaScroll.Content!;
        var tiles = mediaButtons.Values.ToArray();
        if (tiles.Length != 2) throw new Exception("Need two media tiles");
        var last = tiles[^1].TranslatePoint(new Point(tiles[^1].Bounds.Width - 4, tiles[^1].Bounds.Height), surface)!.Value;
        await Step("media-box", surface, new(last.X, last.Y + 12), () => ((Canvas)surface.Children[1]).Children.Count == 1);
        await Step("media-select", tiles[0], new(5, 5), () => mediaSelection.Count == 2);
        bool captured = false;
        tiles[0].PointerCaptureLost += (_, _) => captured = true;
        await Step("media-start", tiles[0], new(15, 15), () => captured);
        var trackId = document.Tracks(seq.Id).First(t => t.Index == 1 && t.Media == TrackMedia.Video).Id;
        await Step("media-end", lanes, new(300, 56), () => document.Tracks(seq.Id).Single(t => t.Id == trackId).Blocks.Count == 2);
        Change(() => document.Undo());
        if (document.Tracks(seq.Id).Single(t => t.Id == trackId).Blocks.Count != 0)
            throw new Exception("Media drop did not undo together");
        Console.WriteLine("WAYLAND_INPUT_OK");
    }

    /// <summary>Verify reuse and invalidation of waveform peak data.</summary>
    private static void VerifyPeakCache(string path)
    {
        var cache = new WaveCache();
        string copy = Path.GetTempFileName();
        try
        {
            if (cache.Read(copy, default) != null || cache.Read(copy, default) != null || cache.Extractions != 1)
                throw new Exception("Invalid waveform failure cache");
            File.Copy(path, copy, true);
            if (cache.Read(copy, default, 100) != null || cache.Read(copy, default, 100) != null ||
                cache.Extractions != 2) throw new Exception("Waveform budget retry");
            var wave = cache.Read(copy, default);
            if (wave == null || wave != cache.Read(copy, default) || cache.Read(copy, default, 100) != null || cache.Extractions != 3)
                throw new Exception("Waveform file replacement");
            File.Delete(copy);
            if (cache.Read(copy, default) != null) throw new Exception("Stale waveform after delete");
        }
        finally { File.Delete(copy); }
    }

    /// <summary>Exercise color controls and viewer sampling.</summary>
    private async Task VerifyColorEditors()
    {
        var initial = new RgbaColor(.12345, .25, .75, .625);
        var wheel = new ColorWheelControl(initial);
        var picker = new ParameterColorPicker(initial);
        var host = new Window { Width = 380, Height = 240, Content = new StackPanel { Children = { wheel, picker } } };
        host.Show(this);
        try
        {
            host.UpdateLayout();
            var popup = picker.Children.OfType<Avalonia.Controls.Primitives.Popup>().Single();
            // Open the color editor for the test field.
            void Open()
            {
                picker.SwatchButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                if (!popup.IsOpen) throw new Exception("Color popup missing");
            }
            int changes = 0;
            picker.ColorCommitted += color => { changes++; wheel.Value = color; };
            Open();
            var hex = popup.Child!.GetVisualDescendants().OfType<TextBox>().Single();
            hex.Text = "#oops";
            SendKey(hex, Key.Enter, KeyModifiers.None);
            if (!popup.IsOpen || changes != 0) throw new Exception("Invalid hex accepted");
            hex.Text = "#00FF0080";
            await Task.Delay(35);
            SendKey(hex, Key.Enter, KeyModifiers.None);
            if (changes != 1 || !popup.IsOpen || wheel.Value != picker.Value || wheel.Value.G != 1)
                throw new Exception("Color picker did not update wheel");
            popup.IsOpen = false;
            picker.Value = initial;
            Open();
            var channels = popup.Child!.GetVisualDescendants().OfType<Slider>().ToArray();
            for (int i = 0; i < 4; i++) channels[i].Value = .11111 * (i + 1);
            await Task.Delay(35);
            channels[3].RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.Left });
            if (changes != 2 || !popup.IsOpen || picker.Value.R != .11111 || picker.Value.A != .44444)
                throw new Exception("Color channel precision");
            hex.Text = "#FF0000";
            SendKey(hex, Key.Escape, KeyModifiers.None);
            if (changes != 2 || popup.IsOpen) throw new Exception("Color escape");
            int begins = 0, ends = 0;
            wheel.GestureStarted += () => begins++;
            wheel.GestureEnded += ok => ends += ok ? 1 : -1;
            using var pointer = new Pointer(97, PointerType.Mouse, true);
            Point point = wheel.TranslatePoint(new Point(72, 42), host)!.Value;
            wheel.RaiseEvent(new PointerPressedEventArgs(wheel, pointer, host, point, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            wheel.RaiseEvent(new PointerEventArgs(PointerMovedEvent, wheel, pointer, host, point, 1,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            wheel.RaiseEvent(new PointerReleasedEventArgs(wheel, pointer, host, point, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            if (begins != 1 || ends != 1 || wheel.Value == picker.Value || wheel.Value.A != picker.Value.A)
                throw new Exception("Color wheel gesture");
            Console.WriteLine("COLOR_CONTROLS_OK");
        }
        finally { host.Close(); }
    }

    internal async Task VerifyBinProxies()
    {
        Begin(EditorSession.Create());
        var root = Directory.CreateTempSubdirectory("oak-proxy-import-");
        try
        {
            string media = Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!;
            File.Copy(media, Path.Combine(root.FullName, "first.mkv"));
            File.Copy(media, Path.Combine(root.CreateSubdirectory("nested").FullName, "second.mkv"));
            using (var linked = EditorSession.Create())
            {
                var original = linked.Import(media);
                var folderId = linked.AddFolder("Folder", null);
                linked.RenameBinEntry(folderId, "新文件夹");
                linked.RenameBinEntry(original, "素材别名");
                EditHistory.Undo();
                if (linked.BinEntries().Single(e => e.Id == original).Label == "素材别名")
                    throw new Exception("Bin rename undo");
                EditHistory.Redo();
                string external = Path.Combine(root.FullName,"first.mkv");
                linked.LinkProxy(original,external);
                if (linked.Proxy(original) is not { Enabled:true, State:ProxyState.Ready }) throw new Exception("Link proxy");
                using var copy = EditorSession.RestoreOve(linked.CaptureOve());
                var item = copy.MediaItems().Single().Id;
                if (copy.BinEntries().Single(e => e.Id == item).Label != "素材别名" ||
                    !copy.BinEntries().Any(e => e.Folder == "新文件夹") || copy.MediaItems().Single().Path != media)
                    throw new Exception("Bin rename persistence");
                Console.WriteLine("BIN_RENAME_OK");
                if (copy.Proxy(item).Path != external) throw new Exception("Restore proxy");
                copy.LinkProxy(item,null);
                if (copy.Proxy(item).Path.Length != 0 || !File.Exists(external)) throw new Exception("Detach proxy");
                Console.WriteLine("LINK_PROXY_OK");
            }
            preferences = preferences with { AutoProxy = true, EnableGenerated = true };
            var cancelled = ImportFiles([root.FullName], tree: true);
            OwnedWindows.Single(w => w.Title == Labels.Import).Close();
            await cancelled;
            if (document.Sources.Count != 0 || proxyCancel != null || status.Text != Labels.Cancelled)
                throw new Exception("Import window cancellation " + status.Text);
            var task = ImportFiles([root.FullName], tree: true);
            if (task.IsCompleted || !OwnedWindows.Any(w => w.Title == Labels.Import))
                throw new Exception("Missing import progress " + status.Text);
            await task;
            for (int i = 0; i < 600 && proxyCancel != null; i++) await Task.Delay(25);
            var ids = document.ProxyTargets([folderButtons.Keys.Single()]);
            if (ids.Length != 2 || ids.Any(id => !document.Proxy(id).Enabled))
                throw new Exception("Missing automatic proxies " + status.Text);

            var submenu = folderButtons.Values.Single().ContextMenu!.Items.OfType<MenuItem>()
                .Single(m => Equals(m.Header, Labels.Translate("avalonia.ProxyMedia", "Proxy media")));
            submenu.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            var disable = submenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, $"{Labels.DisableProxy} (2)"));
            disable.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            if (ids.Any(id => document.Proxy(id).Enabled)) throw new Exception("Folder toggle " + status.Text);
            left.Select(1);
            UpdateLayout();
            var sourceFolder = folderButtons.Keys.Single();
            Change(() => document.NewFolder("Empty"));
            Change(() => document.NewFolder("Target"));
            var folders = folderButtons.Keys.ToArray();
            var target = folders.Last();
            SelectFolder(sourceFolder, KeyModifiers.None);
            SelectFolder(target, KeyModifiers.Shift);
            if (!folderSelection.SetEquals(folders)) throw new Exception("Folder range selection");
            SelectFolder(target, KeyModifiers.Control);
            if (folderSelection.Count != 2 || folderSelection.Contains(target)) throw new Exception("Folder toggle");
            var button = folderButtons[sourceFolder];
            button.Focus();
            SendKey(button, Key.A);
            if (!folderSelection.SetEquals(folders)) throw new Exception("Select all missed folders");
            SendKey(button, Key.C);
            SendKey(button, Key.V);
            if (document.Sources.Count != 4 || folderButtons.Count != 6 ||
                document.ProxyTargets(folderButtons.Keys.Except(folders)).Length != 2)
                throw new Exception("Folder paste " + status.Text);
            Change(() => document.Undo());
            if (document.Sources.Count != 2 || folderButtons.Count != 3) throw new Exception("Folder paste undo");
            SelectBinFolder(sourceFolder);
            var mediaButton = mediaButtons.Values.Single();
            mediaButton.Focus();
            SendKey(mediaButton, Key.A);
            if (SelectedEntries().Length != 2 || folderSelection.Count != 1 || mediaSelection.Count != 1)
                throw new Exception("Mixed bin selection");
            SendKey(mediaButton, Key.Delete, KeyModifiers.None);
            var prompt = OwnedWindows.Single();
            prompt.UpdateLayout();
            ClickEffectItem(prompt.GetVisualDescendants().OfType<Button>().Single(b => !b.IsCancel));
            if (document.Sources.Count != 0 || folderButtons.Count != 0)
                throw new Exception("Mixed bin deletion " + status.Text);
            Change(() => document.Undo());
            SelectParentBinFolder();
            var moving = folders.Where(id => id != target).ToArray();
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(BinFormat, new BinTransfer(document, moving)));
            var receiver = folderButtons[target];
            foreach (var routed in new[] { DragDrop.DragOverEvent, DragDrop.DropEvent })
            {
                var drag = new DragEventArgs(routed, transfer, receiver, default, KeyModifiers.None)
                    { DragEffects = DragDropEffects.Move };
                receiver.RaiseEvent(drag);
                if (!drag.Handled || drag.DragEffects != DragDropEffects.Move) throw new Exception("Rejected folder move");
            }
            if (folderButtons.Count != 1 || !document.ProxyTargets([target]).ToHashSet().SetEquals(ids) ||
                CanMoveBin([target], sourceFolder)) throw new Exception("Folder drag " + status.Text);
            Change(() => document.Undo());
            Change(() => document.Undo());
            Change(() => document.Undo());
            document.Undo();
            if (document.Sources.Count != 0) throw new Exception("Expected one undo for folder import");
            Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        }
        finally { root.Delete(true); }
    }

    /// <summary>Exercise track operations in the workspace fixture.</summary>
    internal async Task VerifyTracks()
    {
        TimelineView.VerifyTargetSelection();
        string original = Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!;
        await Task.Run(() => VerifyPeakCache(original));
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string copy = Path.Combine(folder.FullName, "替换.mkv");
            File.Copy(original, copy);
            await VerifyTracks(copy, original);
            await VerifyWorkspaceTools();
            await ReleaseMedia();
            await VerifyProjectSwitch(Path.Combine(folder.FullName, "还原.ove"));
        }
        catch
        {
            try { await ReleaseMedia(); folder.Delete(true); }
            catch (Exception cleanup) { Console.Error.WriteLine($"Track cleanup: {cleanup.Message}"); }
            throw;
        }
        folder.Delete(true);
    }

    private async Task VerifyWorkspaceTools()
    {
        ReportActivity("P2 smoke", Notice.Warning);
        ShowActivity();
        await Task.Delay(40);
        if (activity == null || !messages[0].Contains("P2 smoke") || activity.Messages.ItemCount == 0)
            throw new Exception("Missing activity history");
        activity.Close();
        SendKey(this, Key.P, KeyModifiers.Control | KeyModifiers.Shift);
        await Task.Delay(40);
        var dialog = OwnedWindows.OfType<Oak.Views.CommandPaletteView>().Single();
        var search = dialog.LayoutRoot.Children.OfType<TextBox>().Single();
        var list = (ListBox)dialog.Scroller.Content!;
        if (list.ItemCount < 4) throw new Exception("Empty command palette");
        search.Text = Local("工作区", "Workspace");
        await Task.Delay(50);
        if (list.ItemCount < 4) throw new Exception("Workspace search");
        SendKey(search, Key.Down, KeyModifiers.None);
        if (list.SelectedIndex != 1) throw new Exception("Command navigation");
        SendKey(search, Key.Escape, KeyModifiers.None);
        Console.WriteLine("WORKSPACE_TOOLS_OK");
    }

    /// <summary>Verify that project switching releases old session state.</summary>
    private async Task VerifyProjectSwitch(string path)
    {
        FileAction(Operation.Save, path);
        string saved = "Autosaved";
        title.Text = saved;
        Apply();
        if (!document.Dirty || !revertItem.IsEnabled) throw new Exception("Missing revert target");
        // Restore the fixture before switching again.
        async Task Revert(bool accept)
        {
            SendKey(this, Key.F12, KeyModifiers.None);
            var prompt = OwnedWindows.Single(w => w.Title == Local("还原项目", "Revert project"));
            prompt.Close(accept);
            for (int i = 0; switching && i < 100; i++) await Task.Delay(20);
            if (switching) throw new Exception("Revert did not finish");
        }
        // Periodic snapshots yield while a preview owns the render lock.
        for (int attempt = 0; document.Dirty && attempt < 100; attempt++)
        {
            SaveLocal(periodic:true, forceFixture:true);
            if (document.Dirty) await Task.Delay(20);
        }
        if (document.Dirty) throw new Exception("Local autosave failed");
        await Revert(false);
        if (windowClosed || title.Text != saved) throw new Exception("Cancelled revert changed project");
        byte[] original = File.ReadAllBytes(path);
        File.WriteAllBytes(path, []);
        await Revert(true);
        if (windowClosed || title.Text != saved || document.Dirty) throw new Exception("Lost project on failed revert");
        File.WriteAllBytes(path, original);
        await Revert(true);
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new Exception("Missing desktop lifetime");
        var restored = (Workspace)desktop.MainWindow!;
        if (!windowClosed || restored.document == null || !restored.document.Sequences.Any(s => s.Name == saved) ||
            restored.document.SavedPath != path ||
            restored.RevertPath != path || EditHistory.CanUndo) throw new Exception("Revert failed: " + status.Text);
        await restored.ReleaseMedia();
        restored.title.Text = "Checkpoint";
        restored.Apply();
        restored.document.Flush();
        string checkpoint = restored.document.Id.ToString("N");
        restored.SaveLocal(forceFixture:true);
        using (var persisted = EditorSession.RestoreOve(File.ReadAllBytes(path)))
            if (!persisted.VideoSequences().Any(s => s.Name == "Checkpoint")) throw new Exception("Reopened autosave failed");
        Console.WriteLine("LOCAL_AUTOSAVE_OK");
        restored.SwitchProject(false);
        var manager = (Workspace)desktop.MainWindow!;
        if (!restored.windowClosed || manager.document != null || manager.windowClosed) throw new Exception("Close project");
        if (manager.recoveries.Children.OfType<Button>().Any(b => Equals(b.Tag, checkpoint)))
            throw new Exception("Stale recovery entry");
        var fresh = Path.Combine(Path.GetDirectoryName(path)!, "startup.db");
        EditorSession.CreateEmptyLibrary(fresh);
        RememberLibrary(fresh);
        var creating = manager.StartProject(["--new-project"]);
        for (int i = 0; i < 250 && manager.OwnedWindows.Count == 0 && !creating.IsCompleted; i++) await Task.Delay(20);
        var wizard = manager.OwnedWindows.Single();
        wizard.UpdateLayout();
        wizard.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await creating;
        if (manager.targetLibrary?.Path != fresh) throw new Exception("Wrong startup library");
        if (manager.document == null || !manager.HasWriterLease || manager.document.Sequences.Count != 1 || manager.RevertPath != null)
            throw new Exception("History leaked or new project is not live");
        SendKey(manager, Key.F12, KeyModifiers.None);
        if (manager.switching || manager.OwnedWindows.Count != 0) throw new Exception("Reverted unsaved document");
        manager.right.Select(4);
        manager.UpdateLayout();
        manager.title.Focus();
        if (TopLevel.GetTopLevel(manager.title) != manager) throw new Exception("Detached project title");
        manager.SetShortcuts(ShortcutFile.Parse("exit\talt-f8"));
        SendKey(manager.title, Key.Q);
        if (manager.windowClosed) throw new Exception("Old quit shortcut active");
        SendKey(manager.title, Key.F8, KeyModifiers.Alt);
        if (!manager.windowClosed) throw new Exception("Rebound quit shortcut");
        Console.WriteLine("PROJECT_SWITCH_OK");
    }

    /// <summary>Release media resources held by the fixture.</summary>
    private async Task ReleaseMedia()
    {
        transport.Stop();
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i = 0; document != null && document.PreviewPending && i < 200; i++)
            await Task.Delay(25);
        if (document?.PreviewPending == true) throw new TimeoutException("Preview did not drain");
        EngineLifetime.ReleaseCachedDecoders();
    }

    // Put a real linked clip partly outside the viewport on either side.
    // The short fixture normally fits in full, masking focus-induced scrolling.
    /// <summary>Check that unrelated edits preserve timeline position.</summary>
    private async Task VerifyStationaryTimeline(Button clip)
    {
        var scroll = timeline.DropSurface.GetVisualAncestors().OfType<ScrollViewer>().First();
        var saved = (scroll.Offset, clip.Width, Left: Canvas.GetLeft(clip), timeline.Head);
        using var mouse = new Pointer(37, PointerType.Mouse, true);
        try
        {
            UpdateLayout();
            clip.Width = 240;
            foreach (var (mode, x) in new[] { ("move", 120d), ("end", 238d), ("start", 2d) })
            {
                split.Focus();
                Canvas.SetLeft(clip, mode == "start" ? scroll.Viewport.Width : 60);
                scroll.Offset = new Vector(120, saved.Offset.Y);
                UpdateLayout();
                var before = scroll.Offset;
                if (before.X != 120) throw new Exception("Missing timeline overflow");
                var point = clip.TranslatePoint(new Point(x, 16), this)!.Value;
                clip.RaiseEvent(new PointerPressedEventArgs(clip, mouse, this, point, 0,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                UpdateLayout();
                if (mouse.Captured is not Canvas lanes) throw new Exception($"No {mode} capture");
                lanes.RaiseEvent(new PointerEventArgs(PointerMovedEvent, lanes, mouse, this, point + new Vector(8, 0), 1,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
                UpdateLayout();
                if (scroll.Offset != before || timeline.Head != saved.Head)
                    throw new Exception($"Timeline jumped during {mode}: {before} → {scroll.Offset}");
                if (!timeline.CancelDrag()) throw new Exception($"Lost {mode} gesture");
            }
            Console.WriteLine("TIMELINE_DRAG_ANCHOR_OK");
        }
        finally
        {
            timeline.CancelDrag();
            clip.Width = saved.Width;
            Canvas.SetLeft(clip, saved.Left);
            scroll.Offset = saved.Offset;
            UpdateLayout();
        }
    }

    /// <summary>Exercise dropping a transition directly from the library.</summary>
    private void VerifyTransitionLibraryDrop(ulong videoTrack)
    {
        var surface = timeline.DropSurface;
        int panel = left.SelectedIndex, category = effectKind.SelectedIndex;
        left.Select(3);
        effectKind.SelectedIndex = 1;
        UpdateLayout();
        // Resolve the destination lane.
        TimelineTrack Lane() => document.Tracks(ActiveSequence.Id).Single(t => t.Id == videoTrack);
        var pair = Lane().Blocks.Where(b => b.IsClip).ToArray();
        if (pair.Length != 2 || !SameCut(pair[0].End, pair[1].Start))
            throw new Exception("Expected two contiguous clips before transition drop");
        // Use the actual layout of the incoming clip, not the default timeline zoom.
        var seam = surface.Children.OfType<Button>().Where(timeline.IsClipButton)
            .Select(b => new Point(Canvas.GetLeft(b), Canvas.GetTop(b) + 12))
            .Where(point => timeline.TrackAt(point)?.Id == videoTrack).OrderBy(point => point.X).Last();
        long start = EditHistory.Position;
        // Simulate a transition drop at the requested position.
        void Drop(TransitionStyle style)
        {
            var source = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, style));
            if (!source.IsEffectivelyVisible || !source.IsEffectivelyEnabled)
                throw new Exception($"Missing video transition in library: {style}");
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(TransitionFormat, new TransitionDrag(this, style)));
            long prior = EditHistory.Position;
            foreach (var routed in new[] { DragDrop.DragOverEvent, DragDrop.DropEvent })
            {
                var drag = new DragEventArgs(routed, data, surface, seam, KeyModifiers.None)
                    { DragEffects = DragDropEffects.Copy };
                surface.RaiseEvent(drag);
                if (!drag.Handled || drag.DragEffects != DragDropEffects.Copy)
                    throw new Exception($"Rejected {style} at seam: {status.Text}");
                if (routed == DragDrop.DragOverEvent && EditHistory.Position != prior)
                    throw new Exception("Hover committed a transition");
            }
            UpdateLayout();
            if (EditHistory.Position != prior + 1) throw new Exception("Transition drop must be one undo step");
        }
        // Verify the resulting transition state.
        TimelineBlock Check(TransitionStyle style)
        {
            var block = Lane().Blocks.Single(b => b.Transition != null);
            if (block.Transition is not { } info || info.Previous != pair[0].Id ||
                info.Next != pair[1].Id || info.Style != style)
                throw new Exception($"Expected {style} on both sides of the same seam");
            return block;
        }
        Drop(TransitionStyle.Iris);
        var original = Check(TransitionStyle.Iris);
        Drop(TransitionStyle.Push);
        var replaced = Check(TransitionStyle.Push);
        if (original.Id != replaced.Id || !SameCut(original.Start, replaced.Start) || !SameCut(original.End, replaced.End))
            throw new Exception("Replacing a transition changed its identity or duration");
        undo.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (Check(TransitionStyle.Iris).Id != original.Id) throw new Exception("Undo did not restore transition");
        undo.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (EditHistory.Position != start || !Lane().Blocks.Select(b => b.Id).SequenceEqual(pair.Select(b => b.Id)))
            throw new Exception("Undo transition insertion changed the clips");
        effectKind.SelectedIndex = category;
        left.Select(panel);
        UpdateLayout();
        Console.WriteLine("TRANSITION_LIBRARY_DROP_OK");
    }

    /// <summary>Exercise track operations with the supplied fixture.</summary>
    // Consume 1,200 frames, then fail the next poll as a disconnected device would.
    private sealed class InterruptedOutput : IPlaybackOutput
    {
        public long Underruns => 0;
        public Task Finished => Task.CompletedTask;
        public readonly List<int> Starts = [];
        public int Releases;
        int polls;
        public void Dispose() { }
        public void Stop(bool release = false) { if (release) Releases++; }
        public Task<long> Exchange(float[]? block, bool restart, EditorPreferences? select, CancellationToken cancel)
        {
            if (restart)
            {
                if (select == null || block == null) throw new Exception("Device not reselected");
                Starts.Add(block.Length / 2);
                return Task.FromResult((long)block.Length / 2);
            }
            if (++polls == 2) throw new IOException("Lost device");
            return Task.FromResult(polls == 1 ? 3600L : 0L);
        }
    }

    private async Task VerifyTracks(string copy, string original)
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        Begin(EditorSession.Create());
        width.Text = "64";
        height.Text = "32";
        Create();
        var seq = selected!.Value;
        VerifyPropertyDetails();
        // Activate a track command.
        void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        timeline.VerifyTrackAlignmentAfterRemoval();
        await VerifyColorEditors();
        // Find the first lane of the requested type.
        TimelineTrack First(TrackMedia kind) => document.Tracks(seq.Id).Single(t => t.Media == kind && t.Index == 0);
        var video = TrackMedia.Video;
        var audio = TrackMedia.Audio;
        // Change a track switch through its control.
        void Toggle(string name, string hint, bool expected)
        {
            UpdateLayout();
            var button = timeline.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Single(b => AutomationProperties.GetName(b) == $"{name} · {hint}");
            if (ToolTip.GetTip(button) as string != hint || button.IsChecked != expected || !button.Focus())
                throw new Exception($"Track state {name} {hint} {button.IsChecked}");
            button.IsChecked = !expected;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        Click(addVideo);
        Click(addAudio);
        if (document.Tracks(seq.Id).Count != 6) throw new Exception("Failed to create tracks");
        var lastTrack = document.Tracks(seq.Id).Single(t => t.Media == audio && t.Index == 2);
        var header = timeline.GetVisualDescendants().OfType<StackPanel>().Single(panel => Equals(panel.Tag, lastTrack.Id));
        header.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, RemoveTrackLabel))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (document.Tracks(seq.Id).Any(t => t.Id == lastTrack.Id)) throw new Exception("Track deletion");
        Click(undo);
        if (!document.Tracks(seq.Id).Any(t => t.Id == lastTrack.Id)) throw new Exception("Track restoration");
        Click(undo);
        Click(undo);
        if (document.Tracks(seq.Id).Count != 4) throw new Exception("Track undo");
        FileAction(Operation.Import, copy);
        var item = document.Sources.Single();
        Toggle("V1", Labels.Lock, false);
        if (!First(video).Locked) throw new Exception("Cannot lock video");
        try { AppendMedia(item); throw new Exception("Append on locked video"); }
        catch (InvalidOperationException) { }
        Toggle("V1", Labels.Lock, true);
        Toggle("A1", Labels.Lock, false);
        try { AppendMedia(item); throw new Exception("Append on locked audio"); }
        catch (InvalidOperationException) { }
        Click(undo);
        sourceViewer.Seek(3);
        sourceViewer.MarkSource(true);
        sourceViewer.Seek(8);
        sourceViewer.MarkSource(false);
        var expected = sourceViewer.SourceSelection(item.Id, seq.FrameRate, long.MaxValue)!.Value;
        AppendMedia(item);
        foreach (var track in new[] { First(video), First(audio) })
        {
            var placed = track.Blocks.Single(b => b.IsClip);
            if (FrameTime.Count(placed.MediaIn, seq.FrameRate) != expected.Offset ||
                FrameTime.Count(placed.End, seq.FrameRate) != expected.Length)
                throw new Exception("Linked source offset or length");
        }
        // Transition selection must be distinct from the underlying clip.
        AddTimelineTransition(First(video).Blocks.Single(b => b.IsClip).Id, true, TransitionStyle.Fade);
        var wedge = First(video).Blocks.Single(b => b.Transition != null);
        var wedgeButton = timeline.DropSurface.Children.OfType<Button>().Single(b => Equals(b.Tag, ("transition", wedge.Id)));
        timeline.SelectClips(false);
        Click(wedgeButton);
        if (timeline.SelectedTransition != wedge.Id || timeline.SelectedClipCount != 0)
            throw new Exception("Timeline transition selection");
        var transitionType = effectStack.Children.OfType<StackPanel>().SelectMany(row => row.Children)
            .OfType<ComboBox>().Single(c => Equals(c.Tag, "transition.type"));
        transitionType.SelectedIndex = (int)TransitionStyle.Slide;
        if (First(video).Blocks.Single(b => b.Id == wedge.Id).Transition?.Style != TransitionStyle.Slide)
            throw new Exception("Transition inspector");
        timeline.DeleteSelection();
        if (First(video).Blocks.Any(b => !b.IsClip)) throw new Exception("Transition delete");
        Click(undo);
        Click(undo);
        Click(undo);
        if (First(video).Blocks.Count != 1) throw new Exception("Transition UI undo");
        Console.WriteLine("TRANSITION_UI_OK");
        Inspect(First(video).Blocks.Single(b => b.IsClip).Id);
        ChangeVideoEffect(() => document.InsertEffect(graph!, "org.olivevideoeditor.Olive.opacity"));
        UpdateLayout();
        var animated = graph!.Effects.Last();
        sequenceViewer.Seek(1);
        var opacityKey = quickTargets.Single(t => t.Field.Node == animated && t.Field.Input.StartsWith("opacity_in:", StringComparison.Ordinal));
        opacityKey.Write();
        UpdateLayout();
        var atMedia = document.Parameters(graph!, animated).Single(f => f.Id == "opacity_in").Keys.Single();
        if (FrameTime.Count(atMedia.Time, seq.FrameRate) != expected.Offset + 1)
            throw new Exception("Quick opacity key ignored source offset");
        Click(undo);
        Click(undo);
        Inspect(null);
        sequenceViewer.Seek(0);
        Click(undo);
        sourceViewer.MarkSource(null);
        AppendMedia(item);
        for (int i = 0; i < 120 && (timeline.Waves.Columns < 80 || timeline.Thumbnails.Drawn != 1); i++) await Task.Delay(25);
        if (timeline.Waves.Columns < 80) throw new Exception($"Missing waveform {timeline.Waves.Columns}");
        if (timeline.Thumbnails.Drawn != 1) throw new Exception("Missing clip thumbnail");
        await sequenceViewer.Pending;
        for (int i = 0; i < 100 && sequenceViewer.PreviewSignal != "SDR"; i++) await Task.Delay(30);
        if (sequenceViewer.PreviewSignal != "SDR") throw new Exception("SDR timeline submitted as HDR");
        Inspect(First(audio).Blocks.Single().Id);
        left.Select(3);
        center.Select(1);
        UpdateLayout();
        var volume = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.olivevideoeditor.Olive.volume"));
        if (!volume.IsEffectivelyVisible || !volume.IsEnabled || !videoTitle.IsVisible)
            throw new Exception("Audio library unavailable");
        var panButton = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.olivevideoeditor.Olive.pan"));
        long selectionHistory = EditHistory.Position;
        ClickEffectItem(volume);
        UpdateLayout();
        CheckEffectSelected(volume, true);
        if (audioChain!.Effects.Count != 0 || EditHistory.Position != selectionHistory)
            throw new Exception("Audio single click applied effect");
        ClickEffectItem(panButton);
        CheckEffectSelected(panButton, true);
        CheckEffectSelected(volume, false);
        ClickEffectItem(volume);
        CheckEffectSelected(volume, true);
        CheckEffectSelected(panButton, false);
        // Locate a track control by identity.
        Button Find(Control parent, string hint) => parent.GetVisualDescendants().OfType<Button>()
            .Single(b => ToolTip.GetTip(b) as string == hint);
        Click(Find(nodeCanvas, Labels.ClipMix));
        await Dispatcher.UIThread.InvokeAsync(() => {}, DispatcherPriority.Background);
        var clipGain = (TextBox)parameterTargets[ClipMixTarget];
        if (!clipGain.IsFocused) throw new Exception("Clip gain focus");
        clipGain.Text = "0.25";
        Click(Find(effectStack, Labels.ClipGain));
        UpdateLayout();
        if (audioChain!.Gain != .25) throw new Exception("Clip gain");
        long beforeQuickKeys = EditHistory.Position;
        sequenceViewer.Seek(2);
        Click(effectStack.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "quick-key")));
        UpdateLayout();
        if (audioChain!.GainKeys.Count != 1 || FrameTime.Count(audioChain.GainKeys[0].Time, seq.FrameRate) != 2 ||
            EditHistory.Position != beforeQuickKeys + 1) throw new Exception("Quick gain button " + status.Text);
        var keyedGain = (TextBox)parameterTargets[ClipMixTarget];
        if (!keyedGain.Focus()) throw new Exception("Focus automated gain");
        keyedGain.Text = "0.6";
        SendKey(keyedGain, Key.K, KeyModifiers.Alt);
        UpdateLayout();
        if (audioChain!.GainKeys.Single().Value != "0.6") throw new Exception("Quick gain shortcut " + status.Text);
        sequenceViewer.Seek(3);
        var keyMenu = quickTargets.Single().Field.Row.ContextMenu!;
        keyMenu.Items.OfType<MenuItem>().Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        UpdateLayout();
        if (audioChain!.GainKeys.Count != 2 || EditHistory.Position != beforeQuickKeys + 3)
            throw new Exception("Quick gain menu " + status.Text);
        Click(undo); Click(undo); Click(undo);
        sequenceViewer.Seek(0);
        UpdateLayout();
        if (audioChain!.GainKeys.Count != 0) throw new Exception("Quick key undo");
        Console.WriteLine("QUICK_KEYS_OK");
        ((TextBox)parameterTargets[ClipMixTarget]).Text = "0.75";
        Click(Find(effectStack, Labels.SetKey));
        UpdateLayout();
        if (audioChain!.GainKeys.Single().Value != "0.75" || Find(effectStack, Labels.ClipGain).IsEnabled)
            throw new Exception("Clip gain automation");
        Click(Find(effectStack, Labels.DeleteKey));
        UpdateLayout();
        if (audioChain!.GainKeys.Count != 0 || !Find(effectStack, Labels.ClipGain).IsEnabled)
            throw new Exception("Static clip gain");
        // Locate the mixer input under test.
        TextBox MixBox(string label) => effectStack.GetVisualDescendants().OfType<TextBox>()
            .Single(b => AutomationProperties.GetName(b) == label);
        MixBox(Labels.ClipPan).Text = "-0.5";
        Click(Find(effectStack, Labels.ClipPan));
        UpdateLayout();
        if (audioChain!.Pan != -.5) throw new Exception("Clip pan");
        MixBox(Labels.FadeIn).Text = ".125";
        MixBox(Labels.FadeOut).Text = "1/4";
        Click(Find(effectStack, Labels.ApplyFades));
        UpdateLayout();
        if (!audioChain!.FadeIn.Equals(new Rational(1, 8)) || !audioChain.FadeOut.Equals(new Rational(1, 4)))
            throw new Exception("Clip fades");
        for (int i = 0; i < 5; i++) Click(undo);
        UpdateLayout();
        if (audioChain!.Gain != 1 || audioChain!.Pan != 0 || audioChain.GainKeys.Count != 0)
            throw new Exception("Undo clip mix");
        ApplyEffectItem(volume);
        UpdateLayout();
        if (audioChain!.Effects.Count != 1) throw new Exception("Keyboard audio apply");
        if (effectStack.GetVisualDescendants().OfType<Button>().Any(b => ToolTip.GetTip(b) as string == Labels.Apply))
            throw new Exception("Redundant audio apply");
        Click(Find(nodeCanvas, Labels.EditParameters));
        await Dispatcher.UIThread.InvokeAsync(() => {}, DispatcherPriority.Background);
        var gain = (TextBox)parameterTargets[0];
        // Resolve the track gain control.
        Slider GainSlider() => effectStack.GetVisualDescendants().OfType<Slider>()
            .Single(s => AutomationProperties.GetName(s) == Labels.AudioName("volume_in"));
        if (!gain.IsFocused) throw new Exception("No audio focus");
        gain.Text = "NaN";
        SendKey(gain, Key.Enter, KeyModifiers.None);
        if (audioChain!.Effects.Single().Values["volume_in"] != 1) throw new Exception("Invalid gain");
        gain.Text = "0.25";
        long audioPosition = EditHistory.Position;
        SendKey(gain, Key.Enter, KeyModifiers.None);
        UpdateLayout();
        if (audioChain!.Effects.Single().Values["volume_in"] != .25 || EditHistory.Position != audioPosition + 1)
            throw new Exception("Audio gain");
        effectSearch.Focus();
        if (EditHistory.Position != audioPosition + 1) throw new Exception("Duplicate audio commit");
        gain = (TextBox)parameterTargets[0];
        if (!gain.Focus()) throw new Exception("Audio refocus");
        gain.Text = "0.30000000000000004";
        if (!effectSearch.Focus()) throw new Exception("Audio focus loss");
        UpdateLayout();
        if (audioChain!.Effects.Single().Values["volume_in"] != .30000000000000004 ||
            ((TextBox)parameterTargets[0]).Text != "0.30000000000000004") throw new Exception("Audio focus commit");
        Click(undo);
        UpdateLayout();
        if (audioChain!.Effects.Single().Values["volume_in"] != .25) throw new Exception("Audio text undo");
        var gainSlider = GainSlider();
        audioPosition = EditHistory.Position;
        gainSlider.Value = .75;
        if (audioChain!.Effects.Single().Values["volume_in"] != .25 || EditHistory.Position != audioPosition)
            throw new Exception("Audio slider committed before release");
        using var audioPointer = new Pointer(7, PointerType.Mouse, true);
        // Complete a continuous mixer gesture.
        void ReleaseAudioSlider(Slider slider) => slider.RaiseEvent(new PointerReleasedEventArgs(slider, audioPointer,
            this, default, 0, new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        ReleaseAudioSlider(gainSlider);
        UpdateLayout();
        if (audioChain!.Effects.Single().Values["volume_in"] != .75 || EditHistory.Position != audioPosition + 1)
            throw new Exception("Audio slider release");
        ReleaseAudioSlider(gainSlider);
        if (EditHistory.Position != audioPosition + 1) throw new Exception("Duplicate audio slider commit");
        Click(undo);
        UpdateLayout();
        if (audioChain!.Effects.Single().Values["volume_in"] != .25) throw new Exception("Audio slider undo");
        var keyboardSlider = GainSlider();
        keyboardSlider.Value = .625;
        keyboardSlider.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.Right });
        UpdateLayout();
        if (audioChain!.Effects.Single().Values["volume_in"] != .625) throw new Exception("Audio keyboard slider");
        Click(undo);
        UpdateLayout();
        ((TextBox)parameterTargets[0]).Text = "0.5";
        Click(effectStack.GetVisualDescendants().OfType<Button>().Single(b =>
            ToolTip.GetTip(b) as string == Labels.SetKey &&
            !b.GetVisualAncestors().Contains(effectStack.Children[0])));
        UpdateLayout();
        if (audioChain!.Effects.Single().Keys.Single().Value != "0.5" || !GainSlider().IsEnabled)
            throw new Exception("Audio automation unavailable");
        var automated = GainSlider();
        var atKey = SequenceTime(ActiveSequence, sequenceViewer.Position);
        automated.Value = .75;
        ReleaseAudioSlider(automated);
        UpdateLayout();
        if (!audioChain!.Effects.Single().Keys.Any(k => SameKeyTime(k.Time, atKey) && k.Value == "0.75"))
            throw new Exception("Audio slider missed playhead");
        Click(undo);
        UpdateLayout();
        Click(effectStack.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "0   0.5"));
        if (((TextBox)parameterTargets[0]).Text != "0.5") throw new Exception("Audio key selection");
        DoubleClickEffectItem(effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.olivevideoeditor.Olive.pan")));
        UpdateLayout();
        if (audioChain!.Effects.Count != 2) throw new Exception("Audio double click apply");
        Click(nodeCanvas.GetVisualDescendants().OfType<Button>().Single(b =>
            ToolTip.GetTip(b) as string == Labels.Later && b.IsEffectivelyEnabled));
        if (audioChain!.Effects[1].Keys.Count != 1) throw new Exception("Audio reorder");
        Click(undo);
        Click(undo);
        UpdateLayout();
        Click(Find(effectStack, Labels.DeleteKey));
        UpdateLayout();
        if (!GainSlider().IsEnabled) throw new Exception("Static audio unavailable");
        Click(Find(nodeCanvas, Labels.Bypass));
        if (audioChain!.Effects.Single().Enabled) throw new Exception("Audio bypass");
        UpdateLayout();
        Click(Find(effectStack, Labels.Activate));
        UpdateLayout();
        Click(Find(nodeCanvas, Labels.DeleteEffect));
        if (audioChain!.Effects.Count != 0) throw new Exception("Remove audio effect");
        foreach (var button in audioButtons.Where(b => b.IsVisible).ToArray())
        {
            ClickEffectItem(button);
            CheckEffectSelected(button, true);
            if (audioChain!.Effects.Count != 0) throw new Exception("Audio single click applied effect");
            ApplyEffectItem(button);
            UpdateLayout();
            if (audioChain!.Effects.Count != 1) throw new Exception("Audio keyboard apply");
            if (audioChain.Effects.Single().Type != (string)button.Tag!) throw new Exception("Audio type");
            if (audioChain.Effects.Single().Type == AudioEffect.Ducking)
            {
                // Locate the track choice control.
                ComboBox Picker(Control panel) => panel.GetVisualDescendants().OfType<ComboBox>()
                    .Single(c => AutomationProperties.GetName(c) == Labels.Sidechain);
                UpdateLayout();
                Picker(nodeCanvas).SelectedIndex = 1;
                UpdateLayout();
                var trigger = document.Tracks(seq.Id).Single(t => t.Media == audio && t.Index == 1);
                if (Picker(effectStack).SelectedIndex != 1 || audioChain!.Effects.Single().SidechainTrack != trigger.Id)
                    throw new Exception("Sidechain trigger");
                Picker(effectStack).SelectedIndex = 0;
                UpdateLayout();
                if (Picker(nodeCanvas).SelectedIndex != 0 || audioChain!.Effects.Single().SidechainTrack != null)
                    throw new Exception("Sidechain reset");
                Click(undo);
                Click(undo);
            }
            Click(undo);
        }
        Inspect(null);
        center.Select(0);
        lower.Select(0);
        left.Select(0);
        UpdateLayout();
        Console.WriteLine("AUDIO_PANEL_OK");
        var device = new InterruptedOutput();
        using (var playback = new PreviewTransport(device))
        {
            long position = sequenceViewer.Position;
            playback.Start(sequenceViewer, document, seq.Id, 0, seq.FrameRate, 4800, true, _ => { });
            await playback.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            sequenceViewer.Seek(position);
            if (device.Releases != 1 || !device.Starts.SequenceEqual([4800, 3600]))
                throw new Exception("Reconnect did not resume at the audible sample");
        }
        Console.WriteLine("AUDIO_RECONNECT_OK");
        VerifyLoudnessScope();
        await VerifyLinkMenu(seq.Id);
        var programFrame = sequenceViewer.RequestedTag;
        var lane = timeline.GetVisualDescendants().OfType<Button>()
            .First(b => b.Content is TextBlock text && text.Text == First(video).Blocks.Single().Name);
        Toggle("A1", Labels.Mute, false);
        Toggle("A1", Labels.Solo, false);
        if (sequenceViewer.RequestedTag != programFrame || !lane.IsAttachedToVisualTree())
            throw new Exception("Audio switch recreated the timeline or requested a video frame");
        Toggle("V1", Labels.VideoOutput, true);
        if (!First(audio).Muted || !First(audio).Solo || !First(video).Muted)
            throw new Exception("Track switches");
        Click(undo);
        Click(undo);
        Click(undo);
        if (!split.Focus()) throw new Exception("Missing timeline focus");
        SendKey(split, Key.A);
        if (timeline.SelectedClipCount != 2) throw new Exception("Select A/V pair");
        var clipButton = timeline.GetVisualDescendants().OfType<Button>()
            .First(b => b.Content is TextBlock text && text.Text == First(video).Blocks.Single().Name);
        await VerifyStationaryTimeline(clipButton);
        if (!clipButton.Focus()) throw new Exception("Clip focus");
        long beforeKeys = sequenceViewer.Position;
        SendKey(clipButton, Key.Home, KeyModifiers.None);
        SendKey(clipButton, Key.Right, KeyModifiers.None);
        if (sequenceViewer.Position != 1) throw new Exception("Clip focus step");
        SendKey(clipButton, Key.J, KeyModifiers.None);
        if (sequenceViewer.Position != 0) throw new Exception("Shuttle back");
        SendKey(clipButton, Key.L, KeyModifiers.None);
        SendKey(clipButton, Key.L, KeyModifiers.None);
        if (transport.Active != sequenceViewer) throw new Exception("Repeated L paused playback");
        SendKey(clipButton, Key.K, KeyModifiers.None);
        if (transport.Active != null) throw new Exception("K did not pause");
        SendKey(clipButton, Key.Space, KeyModifiers.None);
        if (transport.Active != sequenceViewer) throw new Exception("Space activated the clip");
        SendKey(clipButton, Key.Space, KeyModifiers.None);
        if (transport.Active != null || timeline.SelectedClipCount != 2) throw new Exception("Space changed selection");
        sequenceViewer.Seek(beforeKeys);
        SendKey(clipButton, Key.Right, KeyModifiers.Alt);
        if (!timeline.IsKeyboardFocusWithin) throw new Exception("Lost keyboard after nudge");
        SendKey(timeline, Key.Right, KeyModifiers.Alt);
        if (FrameTime.Count(First(video).Blocks.Single(b => b.IsClip).Start, seq.FrameRate) != 2)
            throw new Exception("Repeated nudge");
        Click(undo);
        if (FrameTime.Count(First(video).Blocks.Single(b => b.IsClip).Start, seq.FrameRate) != 1)
            throw new Exception("Nudge linked clip");
        JumpCut(false);
        sequenceViewer.Seek(0);
        JumpCut(true);
        if (sequenceViewer.Position != 1) throw new Exception("Next cut");
        Click(undo);
        split.Focus();
        SendKey(split, Key.A);
        sequenceViewer.Seek(5);
        foreach (var tool in TimelineView.Tools)
        {
            split.Focus();
            SendKey(split, tool.Key, KeyModifiers.None);
            if (timeline.Tool != tool.Tool || timeline.ToolKey != tool.Key) throw new Exception($"Select tool {tool.Key}");
        }
        timeline.SelectTool(Key.V);
        split.Focus();
        SendKey(split, Key.Q, KeyModifiers.None);
        if (FrameTime.Count(First(video).Blocks.Single(b => b.IsClip).MediaIn, seq.FrameRate) != 5)
            throw new Exception($"Ripple head {status.Text}");
        Click(undo);
        split.Focus();
        SendKey(split, Key.OemOpenBrackets, KeyModifiers.None);
        if (FrameTime.Count(First(video).Blocks.Single(b => b.IsClip).Start, seq.FrameRate) != 5)
            throw new Exception($"Trim to playhead {status.Text}");
        Click(undo);
        foreach (var (key, modifiers, caption) in new[]
            {
                (Key.F2, KeyModifiers.None, Local("重命名", "Rename")),
                (Key.R, KeyModifiers.Control, Labels.SpeedTitle)
            })
        {
            if (!split.Focus()) throw new Exception("Missing shortcut focus");
            SendKey(split, Key.A);
            SendKey(split, key, modifiers);
            var dialog = OwnedWindows.Single(w => w.Title == caption);
            if (!dialog.IsVisible || dialog.Content is not StackPanel) throw new Exception($"Shortcut {key}");
            if (key == Key.R)
            {
                dialog.UpdateLayout();
                var value = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Text == "1");
                var applySpeed = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Labels.Apply));
                var originalRevision = document.Revision;
                value.Text = "0%";
                Click(applySpeed);
                if (!dialog.IsVisible || document.Revision != originalRevision) throw new Exception("Invalid clip speed");
                value.Text = "50%";
                Click(applySpeed);
                if (dialog.IsVisible || First(audio).Blocks.Single(b => b.IsClip).Audio?.Speed != .5)
                    throw new Exception($"Apply clip speed {status.Text}");
                Click(undo);
                if (First(audio).Blocks.Single(b => b.IsClip).Audio?.Speed != 1) throw new Exception("Undo speed");
            }
            else dialog.Close();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        var noCaptions = document.ReadCaptions(seq.Id);
        var locked = noCaptions.AddTrack("Locked").Insert(0, 0, 10, "Locked cue").Configure(0, true, true, 7);
        Change(() => document.ReplaceCaptions(seq.Id, noCaptions, locked));
        split.Focus();
        SendKey(split, Key.A);
        if (timeline.SelectedClipCount != 2) throw new Exception("Missing prior clip selection");
        var cue = timeline.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Content is TextBlock { Text: "Locked cue" });
        cue.Focus();
        Click(cue);
        SendKey(cue, Key.Delete, KeyModifiers.Shift);
        if (timeline.SelectedClipCount != 0 || First(video).Blocks.Count != 1 || First(audio).Blocks.Count != 1)
            throw new Exception("Cue selection retained a destructive clip target");
        Click(undo);
        foreach (var (key, modifiers) in new[] { (Key.Back, KeyModifiers.None), (Key.Delete, KeyModifiers.Shift),
            (Key.Back, KeyModifiers.Shift) })
        {
            split.Focus();
            SendKey(split, Key.A);
            SendKey(split, key, modifiers);
            if (First(video).Blocks.Any(b => b.IsClip) || First(audio).Blocks.Any(b => b.IsClip))
                throw new Exception($"Linked delete shortcut {key} {modifiers} {status.Text}");
            Click(undo);
            if (First(video).Blocks.Count != 1 || First(audio).Blocks.Count != 1)
                throw new Exception("Linked delete undo");
        }
        split.Focus();
        SendKey(split, Key.A);
        SendKey(split, Key.C);
        sequenceViewer.Seek(0);
        SendKey(split, Key.X);
        if (First(video).Blocks.Count != 0) throw new Exception("Cut selection");
        SendKey(timeline, Key.V);
        if (First(video).Blocks.Count != 1)
            throw new Exception($"Paste after cut: track={timeline.SelectedTrack}, {status.Text}");
        Click(undo);
        Click(undo);
        split.Focus();
        await CacheSequence(true);
        if (sequenceViewer.CachedFrames != 0) throw new Exception("Unmarked range cached");
        foreach (var (start, end) in new[] { (-1L, 2L), (1L, 1L), (0L, long.MaxValue) })
        {
            try
            {
                await sequenceViewer.CacheFrames(start, end, _ => { }, default);
                throw new Exception("Invalid cache range accepted");
            }
            catch (InvalidOperationException) { }
        }
        SendKey(split, Key.I, KeyModifiers.None);
        sequenceViewer.Seek(9);
        SendKey(split, Key.O, KeyModifiers.None);
        if (document.WorkArea(seq.Id) is not { } area || FrameTime.Count(area.End, seq.FrameRate) != 10)
            throw new Exception($"Range shortcut {status.Text}");
        if (!timeline.ruler.Children.OfType<Border>().Any(b => b.Width > 1)) throw new Exception("Missing marked range");
        await CacheSequence(true);
        if (sequenceViewer.CachedFrames != 10) throw new Exception("Cache marked range: " + status.Text);
        long hits = sequenceViewer.CacheHits;
        sequenceViewer.Seek(8);
        await sequenceViewer.Pending;
        if (sequenceViewer.CacheHits != hits + 1) throw new Exception("Cached frame not used");
        sequenceViewer.Seek(10);
        await sequenceViewer.Pending;
        if (sequenceViewer.CacheHits != hits + 1) throw new Exception("Exclusive cache end");
        ClearCache();
        if (sequenceViewer.CachedFrames != 0) throw new Exception("Cache not cleared");
        var building = CacheSequence(false);
        SendKey(this, Key.Escape, KeyModifiers.None);
        await building;
        if (caching != null) throw new Exception("Cache cancel");
        await CacheSequence(true);
        sequenceViewer.Seek(9);
        await sequenceViewer.Pending;
        Change(() => document.Marker(seq.Id, SequenceTime(seq, 9), "Review"));
        if (sequenceViewer.CachedFrames != 0) throw new Exception("Stale cache after edit");
        Console.WriteLine("SEQUENCE_CACHE_OK");
        if (!timeline.ruler.Children.Any(c => Equals(ToolTip.GetTip(c), "Review"))) throw new Exception("Missing marker");
        Click(undo);
        UseRange(true, false);
        if (sequenceViewer.Position != 0) throw new Exception("Go to in");
        UseRange(false, false);
        if (sequenceViewer.Position != 9) throw new Exception("Go to out");
        Click(undo);
        Click(undo);
        if (document.WorkArea(seq.Id) != null) throw new Exception("Undo marks");
        SendKey(split, Key.A);
        right.Select(4);
        UpdateLayout();
        if (!title.Focus()) throw new Exception("Missing text focus for remapping");
        var unbound = Shortcuts.Registry.Where(entry => entry.Keys.Length == 0).ToArray();
        var missing = unbound.Where(entry => !commandItems.ContainsKey(entry.Id)).ToArray();
        if (unbound.Length != 66 || missing.Length > 0)
            throw new Exception("Menu commands missing: " + string.Join(",", missing.Select(a => a.Id)));
        SetShortcuts(ShortcutFile.Parse("focussourceviewer\talt-f8\nfocusprogramviewer\talt-f9\nopenlibrary\tf8"));
        if (commandItems["openlibrary"].InputGesture?.Key != Key.F8) throw new Exception("Library remap");
        split.Focus();
        SendKey(split, Key.F8, KeyModifiers.Alt);
        if (!sourceViewer.IsKeyboardFocusWithin || PlaybackViewer != sourceViewer || CommandHasFocus("nest"))
            throw new Exception("Source panel focus");
        SendKey(sourceViewer, Key.F9, KeyModifiers.Alt);
        if (!sequenceViewer.IsKeyboardFocusWithin || PlaybackViewer != sequenceViewer || !CommandHasFocus("resetin"))
            throw new Exception("Program panel focus");
        title.Focus();
        bool looping = sequenceViewer.LoopPlayback;
        SetShortcuts(ShortcutFile.Parse("loop\talt-f8"));
        SendKey(title, Key.F8, KeyModifiers.Alt);
        if (sequenceViewer.LoopPlayback != looping) throw new Exception("Menu shortcut stole text focus");
        split.Focus();
        SendKey(split, Key.F8, KeyModifiers.Alt);
        if (sequenceViewer.LoopPlayback == looping || commandItems["loop"].IsChecked == looping)
            throw new Exception("Unbound command shortcut failed");
        SendKey(split, Key.F8, KeyModifiers.Alt);
        SetShortcuts(new());
        SendKey(split, Key.F8, KeyModifiers.Alt);
        if (sequenceViewer.LoopPlayback != looping || commandItems["loop"].InputGesture != null)
            throw new Exception("Unbound command reset failed");
        title.Focus();
        SetShortcuts(ShortcutFile.Parse("prefs\tf8"));
        SendKey(title, Key.F8, KeyModifiers.None);
        var fromText = OwnedWindows.Single();
        fromText.Close();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        split.Focus();
        SetShortcuts(ShortcutFile.Parse("split\talt-f8\nsaveproj\t"));
        SendKey(title, Key.S);
        SendKey(title, Key.F8, KeyModifiers.Alt);
        SendKey(split, Key.K);
        if (First(video).Blocks.Count != 1 || picking) throw new Exception("Old binding or text focus");
        SendKey(split, Key.F8, KeyModifiers.Alt);
        SetShortcuts(new());
        if (First(video).Blocks.Count != 2 || First(audio).Blocks.Count != 2)
            throw new Exception($"Selected split {status.Text}");
        Click(undo);
        SendKey(split, Key.A);
        EditSelection(ClipAction.ToggleEnabled);
        if (First(audio).Blocks.Single().Enabled || First(video).Blocks.Single().Enabled)
            throw new Exception("Disable selected pair");
        Click(undo);
        SendKey(split, Key.A, KeyModifiers.Control | KeyModifiers.Shift);
        if (timeline.SelectedClipCount != 0 || !First(audio).Blocks.Single().Enabled)
            throw new Exception("Deselect or undo disable");
        sequenceViewer.Seek(10);
        long before = EditHistory.Position;
        SendKey(this, Key.K);
        // Compare geometry on either side of the cut.
        void CheckHalves()
        {
            var v = First(video).Blocks;
            var a = First(audio).Blocks;
            if (v.Count != 2 || a.Count != 2) throw new Exception("Default Ctrl+K must split both tracks");
            for (int i = 0; i < 2; i++)
                if (!document.LinkedBlocks(v[i].Id).SequenceEqual([a[i].Id]) ||
                    !document.LinkedBlocks(a[i].Id).SequenceEqual([v[i].Id]))
                    throw new Exception("Incorrect split pair");
        }
        CheckHalves();
        VerifyTransitionLibraryDrop(First(video).Id);
        CheckHalves();
        Click(undo);
        var originalTargets = timeline.Targets.ToHashSet();
        Toggle("V1", Labels.Target, true);
        Toggle("A1", Labels.Target, true);
        SendKey(this, Key.K);
        if (status.Text != Labels.NothingToSplit || EditHistory.Position != before)
            throw new Exception("No target should be a no-op");
        var canvas = timeline.DropSurface;
        var picture = canvas.Children.OfType<Button>().First(b => b.Content is TextBlock);
        var inside = new Point(Canvas.GetLeft(picture) + 15, Canvas.GetTop(picture) + 16);
        // Check membership in the expected track.
        Point InLane(TrackMedia kind) => canvas.Children.OfType<Button>()
            .Where(b => b.Content is TextBlock)
            .Select(b => new Point(Canvas.GetLeft(b) + 15, Canvas.GetTop(b) + 16))
            .First(p => timeline.TrackAt(p)?.Media == kind);
        var videoPoint = InLane(TrackMedia.Video);
        var audioPoint = InLane(TrackMedia.Audio);
        timeline.SelectTool(Key.X);
        if (!timeline.ApplyTool(videoPoint, false) || timeline.SelectedClipCount != 2 ||
            timeline.PrimaryClip != First(video).Blocks.Single().Id || timeline.SelectedTrack != First(video).Id ||
            sequenceViewer.Position != 10)
            throw new Exception("Edit tool selection");
        Click(speechCaptions);
        await Task.Delay(40);
        var clipSpeech = OwnedWindows.Single(w => Equals(w.Tag, "speech-dialog"));
        clipSpeech.UpdateLayout();
        var clipSource = clipSpeech.GetVisualDescendants().OfType<ComboBox>().Single(c => Equals(c.Tag, "speech-source"));
        if (clipSource.SelectedItem?.ToString()?.StartsWith(Labels.Translate("ui.SpeechDialog.clip", "Clip") + " · ") != true)
            throw new Exception("Speech did not default to the selected clip");
        clipSpeech.Close();
        timeline.SelectTool(Key.A);
        timeline.ApplyTool(audioPoint, false);
        timeline.ApplyTool(videoPoint, false);
        var titlePrompt = OwnedWindows.Single(w => w.Title == Labels.AddTextClip);
        UpdateLayout();
        titlePrompt.UpdateLayout();
        if (titlePrompt.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex != 1 ||
            !titlePrompt.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text == timeline.FrameAt(videoPoint.X).ToString()))
            throw new Exception("Add tool placement");
        titlePrompt.Close();
        timeline.SelectTool(Key.R);
        timeline.ApplyTool(videoPoint, false);
        timeline.ApplyTool(audioPoint, false);
        var microphone = OwnedWindows.Single(w => w.Title == Labels.Translate("menu.tools.record", "Record"));
        microphone.UpdateLayout();
        if (microphone.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "record-start")).IsEnabled
            != (preferences.InputDevice.Length != 0)) throw new Exception("Input permission");
        microphone.Close();
        if (EditHistory.Position != before || sequenceViewer.Position != 10) throw new Exception("Tool cancel");
        timeline.SelectTool(Key.D);
        if (!timeline.ApplyTool(inside, false) || timeline.SelectedClipCount != 1)
            throw new Exception("Track selection");
        timeline.SelectClips(false);
        timeline.SelectTool(Key.C);
        timeline.ApplyTool(inside, false);
        if (timeline.BlockCount != 3 || EditHistory.Position != before + 1) throw new Exception($"Razor {status.Text}");
        Click(undo);
        timeline.SelectTool(Key.Z);
        long originalFrame = timeline.FrameAt(960);
        timeline.ApplyTool(inside, false);
        if (timeline.FrameAt(960) >= originalFrame) throw new Exception("Zoom tool");
        timeline.ApplyTool(inside, true);
        if (timeline.FrameAt(960) != originalFrame) throw new Exception("Restore zoom");
        timeline.SelectTool(Key.V);
        if (timeline.ApplyTool(inside, false) || timeline.SelectTool(Key.F12))
            throw new Exception("Pointer intercepted by a different tool");
        if (!timeline.Focus()) throw new Exception("Missing timeline keyboard focus");
        // Measure clip height after resizing tracks.
        double ClipHeight() => canvas.Children.OfType<Button>().First(b => b.Content is TextBlock).Height;
        double originalHeight = ClipHeight();
        foreach (var (plus, minus) in new[] { (Key.Add, Key.Subtract), (Key.OemPlus, Key.OemMinus) })
        {
            if (!TimelineKey(plus, KeyModifiers.Shift) || timeline.FrameAt(960) >= originalFrame ||
                !TimelineKey(minus, KeyModifiers.None) || timeline.FrameAt(960) != originalFrame)
                throw new Exception("Timeline keyboard zoom");
            if (!TimelineKey(plus, KeyModifiers.Control) || ClipHeight() != originalHeight + 18 ||
                !TimelineKey(minus, KeyModifiers.Control) || ClipHeight() != originalHeight)
                throw new Exception("Timeline keyboard track height");
        }
        if (!TimelineKey(Key.S, KeyModifiers.None) || !TimelineKey(Key.S, KeyModifiers.None) ||
            TimelineKey(Key.F12, KeyModifiers.Alt) || EditHistory.Position != before || sequenceViewer.Position != 10)
            throw new Exception("Timeline commands changed the edit");
        timeline.SelectTool(Key.D);
        if (!timeline.ApplyTool(new Point(10000, inside.Y), true) || timeline.SelectedClipCount != 1)
            throw new Exception("Whole track select beyond clip");
        timeline.SelectClips(false);
        timeline.SelectTool(Key.C);
        if (!timeline.ApplyTool(new Point(10000, inside.Y), false) || EditHistory.Position != before)
            throw new Exception("Razor on empty area");
        timeline.SelectTool(Key.V);
        Toggle("V1", Labels.Target, false);
        right.Select(4);
        UpdateLayout();
        if (!title.Focus()) throw new Exception("Missing text focus");
        SendKey(title, Key.K);
        if (EditHistory.Position != before) throw new Exception("Split escaped text input");
        if (!split.Focus()) throw new Exception("No split button");
        SendKey(split, Key.K);
        if (First(video).Blocks.Count != 2 || First(audio).Blocks.Count != 1)
            throw new Exception($"Video-only cut {status.Text}");
        Click(undo);
        Toggle("A1", Labels.Target, false);
        Toggle("V1", Labels.Lock, false);
        Click(split);
        if (First(video).Blocks.Count != 1 || First(audio).Blocks.Count != 2)
            throw new Exception($"Locked video cut {status.Text}");
        Click(undo);
        Click(undo);
        Click(split);
        Click(split);
        if (timeline.BlockCount != 4 || EditHistory.Position != before + 1 || status.Text != Labels.NothingToSplit)
            throw new Exception("Linked split or duplicate cut");
        Click(undo);
        if (timeline.BlockCount != 2) throw new Exception("Incomplete split undo");
        Click(redo);
        if (timeline.BlockCount != 4) throw new Exception("Incomplete split redo");
        timeline.Zoom(2);
        timeline.DropSurface.GetVisualAncestors().OfType<ScrollViewer>().First().Offset = default;
        for (int i = 0; i < 120 && (timeline.Waves.Columns < 165 || timeline.Thumbnails.Drawn != 2); i++) await Task.Delay(25);
        if (timeline.Waves.Columns < 165 || timeline.Waves.Extractions != 1)
            throw new Exception($"Split waveform {timeline.Waves.Columns}, reads {timeline.Waves.Extractions}");
        if (timeline.Thumbnails.Drawn != 2) throw new Exception("Missing split thumbnail");
        await sequenceViewer.Pending;
        await ReleaseMedia();
        File.Delete(copy);
        timeline.Thumbnails.Refresh();
        for (int i = 0; i < 120 && timeline.Thumbnails.Drawn != 0; i++) await Task.Delay(25);
        if (timeline.Thumbnails.Drawn != 0) throw new Exception("Stale offline thumbnail");
        File.Copy(original, copy);
        timeline.Thumbnails.Refresh();
        for (int i = 0; i < 120 && timeline.Thumbnails.Drawn != 2; i++) await Task.Delay(25);
        if (timeline.Thumbnails.Drawn != 2) throw new Exception("Missing restored thumbnail");
        preferences = new EditorPreferences(Width: 640, Height: 360);
        var proxy = proxyButtons[item.Id];
        if (!proxy.IsEnabled || !Equals(proxy.Content, Labels.GenerateProxy)) throw new Exception("Missing proxy");
        Click(proxy);
        for (int i = 0; i < 400 && proxyCancel != null; i++) await Task.Delay(25);
        if (!Equals(proxy.Content, Labels.DisableProxy) || !document.Proxy(item.Id).Enabled)
            throw new Exception($"Proxy generation {status.Text}");
        if (!document.Proxy(item.Id).Path.Contains("640x360", StringComparison.Ordinal))
            throw new Exception($"Proxy dimensions ignored {document.Proxy(item.Id).Path}");
        long current = sequenceViewer.Position;
        Click(proxy);
        if (!Equals(proxy.Content, Labels.EnableProxy) || document.Proxy(item.Id).Enabled)
            throw new Exception("Proxy disable");
        Click(proxy);
        if (!document.Proxy(item.Id).Enabled || sequenceViewer.Position != current) throw new Exception("Proxy enable");
        await sequenceViewer.Pending;
        long proxyHistory = EditHistory.Position;
        ToggleProxyPreview();
        if (preferences.UseProxyMedia || proxyPreview?.IsChecked != false || !document.Proxy(item.Id).Enabled)
            throw new Exception("Global proxy switch modified individual flags");
        ToggleProxyPreview();
        if (!preferences.UseProxyMedia || proxyPreview?.IsChecked != true || EditHistory.Position != proxyHistory ||
            sequenceViewer.Position != current) throw new Exception("Preview toggle moved playhead or changed history");
        ToggleProxies();
        if (document.Proxy(item.Id).Enabled) throw new Exception("Disable proxies");
        ToggleProxies();
        if (!document.Proxy(item.Id).Enabled) throw new Exception("Enable proxies");
        Console.WriteLine("PROXY_CONTROLS_OK");
        title.Text = "Other";
        Create();
        if (timeline.Targets.Count == 0) throw new Exception("No default targets for new sequence");
        Fill(seq);
        if (!timeline.Targets.SetEquals(originalTargets)) throw new Exception("Lost sequence targets");
        Toggle("V1", Labels.Target, true);
        Toggle("A1", Labels.Target, true);
        if (timeline.Targets.Contains(First(video).Id) || timeline.Targets.Contains(First(audio).Id)) throw new Exception("Could not clear targets");
        await sequenceViewer.Pending;
        Fill(document.Sequences.Single(s => s.Name == "Other"));
        Toggle("A1", Labels.Lock, false);
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_CAMERA_LEFT")!);
        var silent = document.Sources.Single(f => !f.HasAudio);
        var host = selected!.Value.Id;
        try { document.CreateMulticam(host, [item.Id, silent.Id], "Locked"); throw new Exception("Locked A1"); }
        catch (InvalidOperationException) { }
        Change(() => document.CreateMulticam(host, [silent.Id, item.Id], "Silent first"));
        if (timeline.BlockCount != 1) throw new Exception("A1 lock blocked silent angle");
        Toggle("V1", Labels.Lock, false);
        try { document.SwitchAngle(host, new(0, 1), 1, false); throw new Exception("Locked V1"); }
        catch (InvalidOperationException) { }
        Console.WriteLine("TRACKS_OK");
    }

    /// <summary>Check link command labels and availability across selections.</summary>
    private async Task VerifyLinkMenu(ulong seq)
    {
        // Resolve the first test lane.
        TimelineTrack First(TrackMedia kind) => document.Tracks(seq).Single(t => t.Media == kind && t.Index == 0);
        // Capture current clips for link assertions.
        Button[] Clips() => timeline.GetVisualDescendants().OfType<Button>()
            .Where(timeline.IsClipButton).OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).ToArray();
        // Locate the context command for linking.
        MenuItem LinkItem(Button button) => button.ContextMenu!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Labels.Link) || Equals(item.Header, Labels.Unlink));
        // Compare the link action and its enabled state.
        void Expect(string label, bool enabled, string stage)
        {
            UpdateLayout();
            var item = LinkItem(Clips().First());
            if (!Equals(item.Header, label) || item.IsEnabled != enabled)
                throw new Exception($"Link menu {stage}: {item.Header} enabled={item.IsEnabled}");
        }
        // Simulate a clip selection click.
        void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        // Invoke linking through the context menu.
        void InvokeLink() => LinkItem(Clips().First())
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (Labels.Link != Local("链接", "Link") || Labels.Unlink != Local("取消链接", "Unlink"))
            throw new Exception("Link menu labels");
        long savedHistory = EditHistory.Position, savedPosition = sequenceViewer.Position;
        try
        {
            split.Focus();
            SendKey(split, Key.A);
            if (timeline.SelectedClipCount != 2) throw new Exception("Link test pair selection");
            Expect(Labels.Unlink, true, "linked pair");

            var empty = document.ReadCaptions(seq);
            var withCue = empty.AddTrack("Clip test").Insert(empty.Tracks.Count, 1, 5, "Mixed");
            Change(() => document.ReplaceCaptions(seq, empty, withCue));
            withCue = document.ReadCaptions(seq);
            var audioBefore = First(TrackMedia.Audio);
            var targeted = document.Tracks(seq).Where(t => t.Media != TrackMedia.Audio).Select(t => t.Id).ToHashSet();
            Change(() => document.DeleteTargetRange(seq, 2, 4, true, targeted));
            if (!audioBefore.Blocks.SequenceEqual(First(TrackMedia.Audio).Blocks) || First(TrackMedia.Audio).Locked ||
                document.ReadCaptions(seq).Tracks.Last().Cues.Last().End != 3 || EditHistory.Position != savedHistory + 2)
                throw new Exception("Range delete changed non-target lanes or lost caption timing");
            Click(undo);
            if (!withCue.ContentEquals(document.ReadCaptions(seq)) || First(TrackMedia.Audio).Locked)
                throw new Exception("Range undo changed subtitles or track locks");
            timeline.Focus();
            SendKey(timeline, Key.A);
            SendKey(timeline, Key.C);
            if (captionClipboard?.MediaStart == null) throw new Exception($"Mixed copy: {status.Text}");
            sequenceViewer.Seek(0);
            SendKey(timeline, Key.V);
            if (EditHistory.Position != savedHistory + 2 || document.ReadCaptions(seq).Tracks.Last().Cues.Single().Id == withCue.Tracks.Last().Cues.Single().Id)
                throw new Exception($"Mixed paste: {status.Text}");
            Click(undo);
            if (!withCue.ContentEquals(document.ReadCaptions(seq))) throw new Exception("Mixed paste undo");
            Click(undo);
            sequenceViewer.Seek(savedPosition);
            var audioTrack = First(TrackMedia.Audio);
            Change(() => document.SetTrack(audioTrack.Id, TrackSwitch.Locked, true));
            timeline.SelectClips(true);
            Expect(Labels.Unlink, false, "locked linked pair");
            Click(undo);
            split.Focus();
            SendKey(split, Key.A);
            Expect(Labels.Unlink, true, "unlocked linked pair");

            InvokeLink();
            var videoId = First(TrackMedia.Video).Blocks.Single().Id;
            var audioId = First(TrackMedia.Audio).Blocks.Single().Id;
            if (document.LinkedBlocks(videoId).Count != 0 || document.LinkedBlocks(audioId).Count != 0)
                throw new Exception("Unlink menu command");
            Expect(Labels.Link, true, "unlinked pair");
            InvokeLink();
            if (!document.LinkedBlocks(videoId).Contains(audioId) || !document.LinkedBlocks(audioId).Contains(videoId))
                throw new Exception("Link menu command");
            Expect(Labels.Unlink, true, "relinked pair");

            InvokeLink();
            timeline.SelectClips(false);
            timeline.SelectTool(Key.D);
            UpdateLayout();
            var videoClip = Clips().OrderBy(Canvas.GetTop).First();
            var point = new Point(Canvas.GetLeft(videoClip) + 5, Canvas.GetTop(videoClip) + 5);
            if (!timeline.ApplyTool(point, true) || timeline.SelectedClipCount != 1)
                throw new Exception("Single clip selection");
            Expect(Labels.Link, false, "single");
            timeline.SelectTool(Key.V);
            timeline.SelectClips(true);
            Expect(Labels.Link, true, "unlinked pair again");
            InvokeLink();
            Expect(Labels.Unlink, true, "restored linked pair");

            AppendMedia(document.Sources.Single());
            await sequenceViewer.Pending;
            timeline.SelectClips(true);
            if (timeline.SelectedClipCount != 4) throw new Exception("Mixed link selection");
            Expect(Labels.Link, false, "mixed");
            var mixed = timeline.Selection();
            var mixedState = document.ResolveClipLinks(seq, mixed);
            if (mixedState.Enabled || mixedState.Action != ClipLinkAction.Link)
                throw new Exception("Mixed link state");
            try
            {
                document.EditClips(seq, mixed, ClipAction.ToggleLinks);
                throw new Exception("Mixed link accepted");
            }
            catch (InvalidOperationException error) when (error.Message.Contains("mixes", StringComparison.OrdinalIgnoreCase)) { }
            Change(() => document.SetTrack(audioTrack.Id, TrackSwitch.Locked, true));
            timeline.SelectClips(true);
            Expect(Labels.Link, false, "locked mixed");
            Click(undo);
            while (EditHistory.Position > savedHistory) Click(undo);
            if (EditHistory.Position != savedHistory || First(TrackMedia.Video).Blocks.Count != 1 ||
                First(TrackMedia.Audio).Blocks.Count != 1 ||
                !document.LinkedBlocks(videoId).Contains(audioId))
                throw new Exception("Link menu cleanup");
            timeline.SelectClips(false);
            sequenceViewer.Seek(savedPosition);
            Console.WriteLine("LINK_MENU_OK");
        }
        finally
        {
            while (EditHistory.Position > savedHistory) Click(undo);
        }
    }

    /// <summary>Exercise installed OpenFX controls in the inspector.</summary>
    internal async Task VerifyOpenFx()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        if (!EditorSession.OpenFxEnabled || launchPlugins != null)
            throw new Exception("OpenFX was not registered before opening a project");
        Begin(EditorSession.Create());
        width.Text = "64";
        height.Text = "32";
        Create();
        var seq = selected!.Value;
        Change(() => document.PlaceTitle(seq.Id, null, 0, 60, "Title"));
        var clip = document.Tracks(seq.Id).SelectMany(t => t.Blocks).Single(b => b.IsClip);
        Inspect(clip.Id);
        left.Select(3);
        UpdateLayout();
        var button = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.quercus.test-plugin"));
        var root = openFxRoot ?? throw new Exception("Missing OpenFX group");
        var category = root.Children["Quercus"].Children["测试"];
        // Change a plug-in switch.
        static void Toggle(Button header) => header.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!category.Items.Contains(button)) throw new Exception("Missing plugin category");
        Toggle(category.Header);
        if (button.IsVisible) throw new Exception("Fold plugin category");
        effectSearch.Text = "测试";
        FilterEffects();
        if (!button.IsVisible) throw new Exception("Search folded plugin group");
        effectSearch.Text = "";
        FilterEffects();
        if (button.IsVisible) throw new Exception("Lost plugin fold state");
        Toggle(category.Header);
        Toggle(root.Header);
        if (category.Header.IsVisible || button.IsVisible) throw new Exception("Fold parent");
        Toggle(root.Header);
        foreach (var kind in new[] { 2, 3, 4, 1, 0 })
        {
            effectKind.SelectedIndex = kind;
            if (button.IsVisible != (kind is 0 or 1 or 4)) throw new Exception("Plugin filter");
        }
        Console.WriteLine("OFX_GROUPS_OK");
        long ofxHistory = EditHistory.Position;
        ClickEffectItem(button);
        UpdateLayout();
        CheckEffectSelected(button, true);
        if (graph?.Effects.Count != 0 || EditHistory.Position != ofxHistory)
            throw new Exception("OFX single click applied");
        DoubleClickEffectItem(button);
        UpdateLayout();
        CheckEffectSelected(button, true);
        if (graph?.Effects.Count != 1) throw new Exception($"OFX insertion {status.Text}");
        var field = effectStack.GetVisualDescendants().OfType<TextBox>().Single(b => Equals(b.Tag, "gain"));
        if (!field.Focus()) throw new Exception("OFX parameter focus");
        field.Text = "0.25";
        if (!effectSearch.Focus()) throw new Exception("OFX focus-loss commit");
        if (document.Parameters(graph, graph.Effects.Single()).Single(p => p.Id == "gain").Value != "0.25")
            throw new Exception($"OFX parameter {status.Text}");
        await sequenceViewer.Pending;
        if (pluginDuration <= 0) throw new Exception("Missing OFX metadata");
        if (Environment.GetEnvironmentVariable("OAK_TEST_OVERLAY") == "1")
        {
            var insert = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.quercus.test-plugin.interact"));
            ApplyEffectItem(insert);
            await sequenceViewer.Pending;
            UpdateLayout();
            ulong interact = graph!.Effects.Last();
            // Find a plug-in group header.
            Button Header() => effectStack.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Tag, interact) && !Equals(b.Content, Labels.Overlay));
            var control = effectStack.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Tag, interact) && Equals(b.Content, Labels.Overlay));
            if (sequenceViewer.EditingOverlay) throw new Exception("Overlay opened without an explicit selection");
            string? automaticStatus = status.Text;
            var automaticGraph = graph;
            Header().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            sequenceViewer.IdleOverlay();
            if (!sequenceViewer.EditingOverlay || sequenceViewer.OverlayEffect != interact ||
                status.Text != automaticStatus || graph != automaticGraph)
                throw new Exception($"Cannot automatically start selected overlay {status.Text}");
            var selectedScreen = sequenceViewer.Children.OfType<Border>().Single();
            SendKey(selectedScreen, Key.Escape, KeyModifiers.None);
            sequenceViewer.IdleOverlay();
            if (sequenceViewer.EditingOverlay) throw new Exception("Escape did not suppress automatic overlay");
            await sequenceViewer.VerifyMissingOverlayFrame(seq, () =>
                Header().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)));
            if (!sequenceViewer.EditingOverlay) throw new Exception("Reselection did not restore overlay");
            sequenceViewer.ClickPlay();
            if (sequenceViewer.EditingOverlay) throw new Exception("Playback did not hide overlay");
            sequenceViewer.ClickPlay();
            await sequenceViewer.Pending;
            sequenceViewer.IdleOverlay();
            if (!sequenceViewer.EditingOverlay) throw new Exception("Pause did not restore selected overlay");
            SendKey(selectedScreen, Key.Escape, KeyModifiers.None);
            control.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (!sequenceViewer.EditingOverlay) throw new Exception($"Cannot start overlay {status.Text}");
            var screen = sequenceViewer.Children.OfType<Border>().Single();
            var point = screen.TranslatePoint(new(screen.Bounds.Width * .5, screen.Bounds.Height * .5), this)
                ?? throw new Exception("Detached overlay");
            using var pointer = new Pointer(5, PointerType.Mouse, true);
            var down = new PointerPressedEventArgs(screen, pointer, this, point, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1);
            screen.RaiseEvent(down);
            if (!down.Handled || pointer.Captured != screen) throw new Exception("Missed pen press");
            screen.RaiseEvent(new PointerEventArgs(PointerMovedEvent, screen, pointer, this, point, 1,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            screen.RaiseEvent(new PointerReleasedEventArgs(screen, pointer, this, point, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            if (pointer.Captured != null) throw new Exception("Missed pen release");
            UpdateLayout();
            var displayed = effectStack.GetVisualDescendants().OfType<TextBox>().Where(b => Equals(b.Tag, "gain")).Last();
            if (!sequenceViewer.EditingOverlay || displayed.Text != "0.375")
                throw new Exception($"Stale gain after pen release {displayed.Text}");
            foreach (var outside in new[] { new Point(-1, 0), new Point(0, -1), new Point(10000, 0), new Point(0, 10000) })
            {
                screen.RaiseEvent(new PointerEventArgs(PointerMovedEvent, screen, pointer, this, outside, 3,
                    new(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
                screen.RaiseEvent(new PointerPressedEventArgs(screen, pointer, this, outside, 4,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                if (sequenceViewer.DraggingOverlay) throw new Exception("Outside press captured OFX pen");
            }
            sequenceViewer.VerifyOverlayLimits();
            SendKey(screen, Key.Right, KeyModifiers.None);
            screen.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = Key.Right });
            SendKey(screen, Key.Escape, KeyModifiers.None);
            if (sequenceViewer.EditingOverlay) throw new Exception("Overlay not closed");
            await sequenceViewer.Pending;
            var current = graph!;
            var gain = document.Parameters(current, current.Effects.Last()).Single(p => p.Id == "gain");
            if (gain.Value != "0.375") throw new Exception($"Missing pen commit {gain.Value}");
            Change(() => document.SetParameter(current, current.Effects.Last(), gain, "0.625"));
            await sequenceViewer.Pending;
            UpdateLayout();
            effectStack.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Tag, graph!.Effects.Last()) && Equals(b.Content, Labels.Overlay))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            screen.RaiseEvent(new PointerPressedEventArgs(screen, pointer, this, point, 3,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            if (pointer.Captured != screen) throw new Exception("Missing capture before save");
            string target = Path.Combine(Path.GetTempPath(), $"drag-{Guid.NewGuid():N}.ove");
            try
            {
                chooseFile = _ => Task.FromResult<string?>(target);
                Pick(Operation.Save);
                for (int i = 0; i < 100 && picking; i++) await Task.Delay(40);
                if (pointer.Captured != null || sequenceViewer.EditingOverlay || !File.Exists(target))
                    throw new Exception($"Overlay capture on save {status.Text}");
                using var reopened = EditorSession.RestoreOve(File.ReadAllBytes(target));
                var savedSequence = reopened.VideoSequences().Single().Id;
                var savedClip = reopened.Tracks(savedSequence).SelectMany(t => t.Blocks).Single(b => b.IsClip);
                var saved = reopened.Graph(savedSequence, savedClip.Id);
                if (saved.Effects.Count != 2 ||
                    reopened.Parameters(saved, saved.Effects[1]).Single(p => p.Id == "gain").Value != "0.375" ||
                    reopened.Parameters(saved, saved.Effects[0])
                    .Single(p => p.Id == "gain").Value != "0.25")
                    throw new Exception("Lost plugin parameters during drag save");
            }
            finally { chooseFile = ChooseFile; File.Delete(target); }
            Console.WriteLine("OVERLAY_UI_OK");
        }
        var slow = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.quercus.test-plugin.slow"));
        DoubleClickEffectItem(slow);
        for (int i = 0; i < 100 && (!cancelPlugin.IsVisible || shownRender != OpenFxRender.Active); i++) await Task.Delay(40);
        if (!cancelPlugin.IsVisible || !cancelPlugin.IsEnabled || shownRender == null)
            throw new Exception($"Missing progress button {status.Text}");
        string copy = Path.Combine(Path.GetTempPath(), $"ofx-{Guid.NewGuid():N}.ove");
        try
        {
            chooseFile = _ => Task.FromResult<string?>(copy);
            Pick(Operation.Save);
            if (!picking || File.Exists(copy)) throw new Exception($"Save did not yield to preview {status.Text} {document.PreviewPending}");
            cancelPlugin.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (cancelPlugin.IsEnabled || shownRender.Cancel()) throw new Exception("Duplicate plugin cancel allowed");
            await sequenceViewer.Pending;
            for (int i = 0; i < 50 && (cancelPlugin.IsVisible || picking); i++) await Task.Delay(40);
            if (cancelPlugin.IsVisible || picking || !File.Exists(copy) || new FileInfo(copy).Length == 0)
                throw new Exception($"Plugin cancel and save {status.Text}");
        }
        finally { chooseFile = ChooseFile; File.Delete(copy); }
        SelectPage("effects");
        var browser = effectsBrowser!;
        effectsPanels[2].Select(1);
        browser.Filter.SelectedIndex=2;
        browser.Search.Text="org.quercus.test-plugin";
        browser.RefreshResults();
        UpdateLayout();
        var filters = browser.Groups.Items.OfType<OakEffects.EffectGroup>().SelectMany(g => g.Entries).ToArray();
        var fxType=filters.Single(entry => entry.Id=="org.quercus.test-plugin");
        if (!fxType.Group.Contains("测试") || filters.Any(entry => !entry.OpenFx)) throw new Exception("OpenFX composition filter");
        var model = effectsView!.Model;
        model.Add(System.Text.Json.Nodes.JsonNode.Parse("""{"id":1,"source":{"solid":{"size":[64,32],"rgba":[255,0,0,255]}}}""")!.AsObject());
        browser.Selected!(fxType.Id);
        if (model.Stack.Count != 1) throw new Exception("OpenFX insert: "+model.Status);
        var param=model.Stack[0].Inputs.Single(p => p.Key=="animatedGain");
        byte[] SampleFx()
        {
            using var player=OakEffects.Editor.Player(model.Json,model.Bindings,0);
            var pixels=new byte[player.FrameBytes];
            player.Render(0,1,pixels);
            return pixels;
        }
        var firstFrame=SampleFx();
        param.Value="0.25";
        model.SetInput(param);
        if (firstFrame.SequenceEqual(SampleFx())) throw new Exception("Unchanged OpenFX frame");
        for (int i = 0; i < 400 && effectsView.PreviewPending; i++) await Task.Delay(25);
        if (effectsView.PreviewPending || model.HasError) throw new Exception("OpenFX preview: " + model.Error);
        Console.WriteLine($"COMPOSITION_OFX_OK {model.Plugins.Count}");
        Console.WriteLine("OPENFX_UI_OK");
    }

    /// <summary>Exercise caption and title editing through the workspace.</summary>
    internal async Task VerifyCaptions()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        var opened = new List<Operation>();
        chooseFile = op => { opened.Add(op); return Task.FromResult<string?>(null); };
        await StartProject(["--open-project"]);
        await StartProject(["--open-library"]);
        chooseFile = ChooseFile;
        if (document != null || !opened.SequenceEqual([Operation.Open, Operation.Library]))
            throw new Exception("Startup file picker routing");
        Begin(EditorSession.Create());
        if (addCaptionTrack.IsEnabled) throw new Exception("Caption button without a sequence");
        width.Text = "640";
        height.Text = "360";
        Create();
        // Activate a caption control.
        static void Click(Button button)
        {
            if (!button.IsEnabled) throw new Exception($"Disabled {button.Content}");
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        // Find the requested subtitle control.
        Button Find(int index, string label) => captionRows.Children[index].GetVisualDescendants()
            .OfType<Button>().Single(b => b.Content as string == label);
        var id = selected!.Value.Id;
        Click(speechCaptions);
        await Task.Delay(40);
        var speechDialog = OwnedWindows.Single(w => Equals(w.Tag, "speech-dialog"));
        speechDialog.UpdateLayout();
        // Locate a transcription command.
        Button SpeechAction(string tag) => speechDialog.GetVisualDescendants().OfType<Button>()
            .Single(b => Equals(b.Tag, tag));
        if (SpeechAction("speech-transcribe").IsEnabled || SpeechAction("speech-generate").IsEnabled)
            throw new Exception("Empty sequence speech controls enabled");
        speechDialog.Close();
        // Resolve a subtitle lane from the fixture.
        CaptionTrack Track(int index) => document.ReadCaptions(id).Tracks[index];
        // Find the open title editor.
        Window TextWindow(string name)
        {
            if (Avalonia.Application.Current?.ApplicationLifetime is not
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                throw new Exception("Desktop lifetime missing");
            var window = desktop.Windows.Single(w => w.Title == name);
            window.UpdateLayout();
            return window;
        }
        // Submit text through its dialog.
        static Button SubmitText(Window dialog, string label) => dialog.GetVisualDescendants().OfType<Button>()
            .Single(b => Equals(b.Content, label));
        // Read the editable text body.
        static TextBox Body(Window dialog) => dialog.GetVisualDescendants().OfType<TextBox>()
            .Single(b => Equals(b.Tag, "title"));
        int initial = document!.Tracks(id).Count;
        foreach (var kind in Enum.GetValues<VideoGenerator>())
        {
            var preset = videoGroups.SelectMany(g => g.Items).Single(b => Equals(b.Tag, kind));
            DoubleClickEffectItem(preset);
            await Task.Delay(40);
            var dialog = TextWindow(GeneratorLabel(kind));
            if (dialog.GetVisualDescendants().OfType<TextBox>().Any(t => Equals(t.Tag, "title")))
                throw new Exception("Generator exposed title text");
            Click(SubmitText(dialog, Labels.Apply));
            if (dialog.IsVisible || document.Tracks(id).Count != initial + 1)
                throw new Exception("Generator placement failed: " + kind);
            if (kind == VideoGenerator.Adjustment)
            {
                var adjustment = document.Tracks(id).SelectMany(t => t.Blocks).Single(b => b.IsAdjustment);
                Inspect(adjustment.Id);
                var opacityButton = effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, "org.olivevideoeditor.Olive.opacity"));
                DoubleClickEffectItem(opacityButton);
                if (graph?.Clip != adjustment.Id || graph.Effects.Count != 1 ||
                    !effectHeaders.ContainsKey(graph.Effects[0]) ||
                    !nodeCanvas.Children.OfType<Button>().Any(b => Equals(b.Tag, ("parameters", graph.Effects[0]))))
                    throw new Exception("Adjustment effect not editable in both inspector and node canvas");
                Change(() => document.Undo());
                Inspect(null);
                Console.WriteLine("ADJUSTMENT_UI_OK");
            }
            Change(() => document.Undo());
            if (document.Tracks(id).Count != initial) throw new Exception("Generator undo failed");
        }
        var tonePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".wav");
        try
        {
            chooseFile = op => op == Operation.TestTone ? Task.FromResult<string?>(tonePath) : throw new Exception("Tone picker");
            Pick(Operation.TestTone);
            if (!File.Exists(tonePath) || !document.Tracks(id).Any(t => t.Media == TrackMedia.Audio && t.Blocks.Any(b => b.IsClip)))
                throw new Exception("Test tone missing: " + status.Text);
            Change(() => document.Undo());
            if (document.Tracks(id).Count != initial) throw new Exception("Test tone undo");
        }
        finally
        {
            chooseFile = ChooseFile;
            // The decoder can retain the WAV until engine shutdown on Windows.
            // The desktop harness owns TEMP and removes it after process exit.
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("OAK_SMOKE_STATE") == null)
                File.Delete(tonePath);
        }
        AddTrack(TrackMedia.Video);
        var lane = document.Tracks(id).Last(t => t.Media == TrackMedia.Video);
        DropGenerator(VideoGenerator.ColorBars, lane.Id, 7);
        var dropped = document.Tracks(id).Single(t => t.Id == lane.Id).Blocks.Single(b => b.IsClip);
        var rate = selected.Value.FrameRate;
        if (FrameTime.Count(dropped.Start, rate) != 7 || FrameTime.Count(dropped.End, rate) != 7 + EditorSession.GeneratorFrames(rate))
            throw new Exception("Generator drop ignored the target frame");
        Change(() => document.Undo());
        Change(() => document.Undo());
        Console.WriteLine("GENERATOR_UI_OK");
        UpdateLayout();
        if (addTitle.Parent is not Grid toolbar || Grid.GetColumn(addTitle) != 0 ||
            !toolbar.Children.OfType<ScrollViewer>().Any() || !addTitle.IsEnabled ||
            AutomationProperties.GetName(addTitle) != Labels.AddTextClip)
            throw new Exception("Text clip action must stay outside the scrolling tool strip");
        Click(addTitle);
        await Task.Delay(40);
        var createText = TextWindow(Labels.AddTextClip);
        Click(SubmitText(createText, Labels.Apply));
        if (!createText.IsVisible) throw new Exception("Blank text accepted");
        Click(SubmitText(createText, Labels.Discard));
        if (document.Tracks(id).Count != initial) throw new Exception("Created a track on cancel");
        Click(addTitle);
        await Task.Delay(40);
        createText = TextWindow(Labels.AddTextClip);
        Body(createText).Text = "标题 Title";
        Click(SubmitText(createText, Labels.Apply));
        UpdateLayout();
        var block = document.Tracks(id).SelectMany(t => t.Blocks).Single(b => b.IsClip);
        Inspect(block.Id);
        UpdateLayout();
        if (!effectStack.GetVisualDescendants().OfType<TextBox>().Any(b => Equals(b.Tag, "font_size_in")))
            throw new Exception("No text style controls");
        {
            // Resolve a vector component field.
            TextBox Component(string tag) =>
                effectStack.GetVisualDescendants().OfType<TextBox>().Single(b => Equals(b.Tag, tag));
            // Find a field by its title parameter.
            string TitleField(string name)
            {
                var view = document.Graph(id, block.Id);
                var title = document.Title(view) ?? throw new Exception("Missing title");
                return document.Parameters(view, title.Node).Single(f => f.Id == name).Value;
            }

            await sequenceViewer.Pending;
            sequenceViewer.IdleOverlay();
            if (!sequenceViewer.EditingOverlay || sequenceViewer.OverlayEffect != document.Title(graph!)?.Node)
                throw new Exception("Selecting a title did not expose its viewer handles");
            long dragHistory = EditHistory.Position;
            string preDragPosition = TitleField("pos_in");
            sequenceViewer.DragGuide(this, .5, .5, .55, .6);
            if (TitleField("pos_in") == preDragPosition || EditHistory.Position != dragHistory + 1)
                throw new Exception("Title handle did not commit one move");
            Click(undo);
            if (TitleField("pos_in") != preDragPosition) throw new Exception("Undo title move");
            Inspect(block.Id);
            UpdateLayout();
            await sequenceViewer.Pending;
            sequenceViewer.IdleOverlay();
            var titleNode = document.Title(graph!)!.Value.Node;
            var measured = document.TitleExtent(titleNode, new Rational(0, 1));
            if (TitleField("auto_size_in") != "1") throw new Exception("Moving changed automatic sizing");
            double edgeX = .5 + measured.Width / (2d * ActiveSequence.Width);
            double edgeY = .5 + measured.Height / (2d * ActiveSequence.Height);
            sequenceViewer.DragGuide(this, edgeX, edgeY, edgeX - .05, edgeY - .05);
            if (EditHistory.Position != dragHistory + 1 || TitleField("auto_size_in") != "0" ||
                TitleField("size_in") != $"{measured.Width - 32} {measured.Height - 18}" ||
                TitleField("pos_in") != "-16 -9")
                throw new Exception($"Title corner did not resize about the opposite corner: {TitleField("size_in")} {TitleField("pos_in")}");
            Click(undo);
            if (TitleField("auto_size_in") != "1" || TitleField("pos_in") != preDragPosition)
                throw new Exception("Undo title resize did not restore automatic sizing and position");
            Inspect(block.Id);
            UpdateLayout();
            Console.WriteLine("TITLE_HANDLES_OK");
            var x = Component("pos_in:0");
            var y = Component("pos_in:1");
            var width = Component("size_in:0");
            var height = Component("size_in:1");
            string initialPosition = TitleField("pos_in"), initialSize = $"{measured.Width} {measured.Height}";
            string originalY = y.Text!;
            if ($"{x.Text} {y.Text}" != initialPosition || $"{width.Text} {height.Text}" != initialSize)
                throw new Exception($"Title component mismatch: {x.Text} {y.Text} / {width.Text} {height.Text} vs {initialPosition} / {initialSize}");
            var inputs = effectStack.GetVisualDescendants().OfType<Control>().ToArray();
            var toggle = inputs.OfType<CheckBox>().Single(b => Equals(b.Tag, "outline_enabled_in"));
            var color = inputs.OfType<ParameterColorPicker>().Single(b => Equals(b.Tag, "outline_color_in"));
            if (inputs.OfType<TextBox>().Any(b =>
                    b.Tag is "pos_in" or "size_in" or "outline_enabled_in" or "outline_color_in"))
                throw new Exception("Duplicate raw title control");

            // Read the displayed parameter label.
            string ParameterCaption(string name)
            {
                var editor = effectStack.GetVisualDescendants().OfType<TextBox>()
                    .Single(c => Equals(c.Tag, name) || Equals(c.Tag, $"{name}:0"));
                var row = editor.GetVisualAncestors().OfType<Grid>()
                    .First(g => g.Children.OfType<TextBlock>().Any());
                return row.Children.OfType<TextBlock>().Single().Text ?? "";
            }
            foreach (var name in new[] { "outline_width_in", "glow_radius_in", "size_in", "position_in", "pos_in" })
                if (!IsPixelParameter("org.olivevideoeditor.Olive.text3", name))
                    throw new Exception($"Missing text pixel parameter {name}");
            if (IsPixelParameter("org.olivevideoeditor.Olive.text3", "font_size_in") ||
                IsPixelParameter("org.olivevideoeditor.Olive.transform", "size_in"))
                throw new Exception("Pixel suffix leaked to an unrelated parameter");
            var titleView = document.Graph(id, block.Id);
            var titleIds = document.Parameters(titleView, document.Title(titleView)!.Value.Node)
                .Select(f => f.Id).ToHashSet();
            foreach (var name in new[] { "outline_width_in", "glow_radius_in", "size_in", "position_in", "pos_in" })
            {
                if (!titleIds.Contains(name)) continue;
                string caption = ParameterCaption(name);
                if (!caption.EndsWith(" (px)", StringComparison.Ordinal))
                    throw new Exception($"Missing pixel suffix on {name}: {caption}");
            }
            if (!titleIds.Contains("size_in") || !(titleIds.Contains("pos_in") || titleIds.Contains("position_in")))
                throw new Exception("Missing title pixel parameters");
            if (ParameterCaption("font_size_in").Contains("(px)", StringComparison.Ordinal))
                throw new Exception("Font size must not have a pixel suffix");

            // Compare horizontal positions in inspector coordinates.
            double Left(Control control) => control.TranslatePoint(default, effectStack)!.Value.X;
            if (Left(x) <= 0 || Math.Abs(Left(x) - Left(width)) > 1 || Math.Abs(Left(y) - Left(height)) > 1 ||
                Math.Abs(Left(x) - Left(toggle)) > 1 || Math.Abs(Left(x) - Left(color)) > 1)
                throw new Exception("Title component inputs are not aligned");
            x.Text = "-3.25";
            SendKey(x, Key.Enter, KeyModifiers.None);
            UpdateLayout();
            if (TitleField("pos_in") != $"-3.25 {originalY}") throw new Exception("Position X edit");
            y = Component("pos_in:1");
            y.Text = "12.5";
            SendKey(y, Key.Enter, KeyModifiers.None);
            if (TitleField("pos_in") != "-3.25 12.5") throw new Exception("Position Y edit changed X");
            // Exercise title centering for the selected axis.
            void CenterTitle(int axis)
            {
                UpdateLayout();
                Click(effectStack.GetVisualDescendants().OfType<Button>()
                    .Single(b => Equals(b.Tag, $"pos_in:center:{axis}")));
            }
            CenterTitle(0);
            if (TitleField("pos_in") != "0 12.5") throw new Exception("Horizontal center changed Y");
            Click(undo);
            CenterTitle(1);
            if (TitleField("pos_in") != "-3.25 0") throw new Exception("Vertical center changed X");
            Click(undo);
            if (TitleField("pos_in") != "-3.25 12.5") throw new Exception("Undo centering");
            Click(undo);
            if (TitleField("pos_in") != $"-3.25 {originalY}") throw new Exception("Undo position Y");
            Click(undo);
            UpdateLayout();
            if (TitleField("pos_in") != initialPosition) throw new Exception("Undo position X");
            Console.WriteLine("INSPECTOR_COMPONENTS_OK");
            VerifyTitleMotion(id, block.Id);
        }
        var clipButton = timeline.GetVisualDescendants().OfType<Button>().Single(b =>
            b.Parent is Canvas && b.Content is TextBlock && b.Width > 100);
        using var pointer = new Pointer(4, PointerType.Mouse, true);
        var point = clipButton.TranslatePoint(new Point(20, 20), this)!.Value;
        clipButton.RaiseEvent(new PointerPressedEventArgs(clipButton, pointer, this, point, 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 2));
        await Task.Delay(40);
        var editText = TextWindow(Labels.EditTextClip);
        if (Body(editText).Text != "标题 Title") throw new Exception("Original text");
        Body(editText).Text = "修改";
        Click(SubmitText(editText, Labels.Apply));
        if (document.Title(document.Graph(id, block.Id))?.Text != "修改") throw new Exception("Revise title");
        timeline.SelectClips(true);
        ConvertTitleDialog();
        await Task.Delay(40);
        var transfer = TextWindow(Labels.ConvertTitles);
        var tag = transfer.GetVisualDescendants().OfType<TextBox>().Single(t => t.Text == "und");
        var unchanged = document.Revision;
        tag.Text = "bad_tag";
        Click(SubmitText(transfer, Labels.Apply));
        if (!transfer.IsVisible || unchanged != document.Revision) throw new Exception("Invalid conversion dirtied project");
        tag.Text = "zh";
        Click(SubmitText(transfer, Labels.Apply));
        if (transfer.IsVisible || Track(0).Cues.Single().Text != "修改") throw new Exception("Convert title");
        Click(undo);
        if (document.ReadCaptions(id).Tracks.Count != 0) throw new Exception("Undo conversion");
        Click(undo);
        if (document.Title(document.Graph(id, block.Id))?.Text != "标题 Title") throw new Exception("Undo title edit");
        Click(undo);
        if (document.Tracks(id).Count != initial) throw new Exception("Undo title creation");
        Click(addCaptionTrack);
        Click(addCaptionTrack);
        UpdateLayout();
        if (!captionRows.IsEffectivelyVisible || captionRows.Children.Count != 2 ||
            Track(0).Anchor != 7 || Track(1).Anchor != 1)
            throw new Exception($"Caption tracks {status.Text}");
        // Insert a test cue using the workspace controls.
        void Insert(int index, string start, string length, string text)
        {
            captionTrack.SelectedIndex = index;
            captionStart.Text = start;
            captionLength.Text = length;
            captionText.Text = text;
            Click(Find(index, Labels.InsertCaption));
        }
        foreach (var (start, length, text) in new[] { ("x", "1", "a"), ("-1", "2", "a"),
            ("0", "-", "a"), ("0", "0", "a"), (int.MaxValue.ToString(), "1", "a"),
            ("0", long.MaxValue.ToString(), "a"), ("0", "1", " "), ("0", "1", "a\0b") })
        {
            Insert(0, start, length, text);
            if (status.Text != Labels.InvalidCaption || timeline.BlockCount != 0)
                throw new Exception("Invalid caption accepted");
        }
        Insert(0, "5", "30", "中文");
        Insert(1, "5", "45", "English");
        await sequenceViewer.Pending;
        for (int i = 0; i < 100 && !sequenceViewer.Presented; i++)
        {
            await Task.Delay(40);
            sequenceViewer.RequestFeedback();
        }
        if (!sequenceViewer.Presented || sequenceViewer.Position != 5 || timeline.BlockCount != 2 ||
            captionStart.Text != "50" || !string.IsNullOrEmpty(captionText.Text))
            throw new Exception($"Missing caption {status.Text} {sequenceViewer.Presented} pos={sequenceViewer.Position} blocks={timeline.BlockCount} start={captionStart.Text} text={captionText.Text}");
        long before = EditHistory.Position;
        Insert(1, "6", "2", "Conflict");
        if (Track(1).Cues.Count != 3 || EditHistory.Position != before + 1) throw new Exception("Subtitle overwrite");
        Click(undo);
        Click(Find(0, Labels.Lock));
        if (!Track(0).Locked || Find(0, Labels.InsertCaption).IsEnabled || Find(0, Labels.ApplyPosition).IsEnabled)
            throw new Exception("Caption lock");
        Click(Find(0, Labels.Hide));
        if (Track(0).Visible) throw new Exception("Hide locked track");
        Click(Find(0, Labels.Show));
        Click(Find(0, Labels.Unlock));
        var layout = captionRows.Children[0].GetVisualDescendants().OfType<Expander>().Single();
        layout.IsExpanded = true;
        UpdateLayout();
        var offset = ((StackPanel)layout.Content!).GetVisualDescendants().OfType<TextBox>()
            .Single(b => Equals(b.Tag, Labels.LayoutFields[0]));
        offset.Text = "NaN";
        Click(Find(0, Labels.ApplyPosition));
        if (document.ReadCaptions(id).Layout(0).X != 0) throw new Exception("Nonfinite position");
        offset.Text = "0.125";
        // Find the anchor selector for one caption track.
        ComboBox Anchor(int track) => captionRows.Children[track].GetVisualDescendants().OfType<ComboBox>()
            .Single(c => AutomationProperties.GetName(c) == Labels.Anchor);
        var vertical = ((StackPanel)layout.Content!).GetVisualDescendants().OfType<TextBox>()
            .Single(b => Equals(b.Tag, Labels.LayoutFields[1]));
        Anchor(0).SelectedIndex = 8;
        vertical.Text = "-0.25";
        // Exercise cue centering.
        void CenterCaption(int axis) => Click(((StackPanel)layout.Content!).GetVisualDescendants().OfType<Button>()
            .Single(b => Equals(b.Tag, $"caption:center:{axis}")));
        CenterCaption(1);
        if (Anchor(0).SelectedIndex != 5 || vertical.Text != "0" || offset.Text != "0.125")
            throw new Exception("Caption vertical centering");
        vertical.Text = "-0.25";
        CenterCaption(0);
        if (Anchor(0).SelectedIndex != 4 || offset.Text != "0" || vertical.Text != "-0.25")
            throw new Exception("Caption horizontal centering");
        vertical.Text = "0";
        offset.Text = "0.125";
        Anchor(1).SelectedIndex = 5;
        Click(Find(0, Labels.Hide));
        if (status.Text != Labels.PendingLayout || !Track(0).Visible) throw new Exception("Lost layout draft");
        captionRows.Children[0].GetVisualDescendants().OfType<ComboBox>()
            .Single(c => AutomationProperties.GetName(c) == Labels.Anchor).SelectedIndex = 3;
        Click(Find(0, Labels.ApplyPosition));
        UpdateLayout();
        if (Anchor(1).SelectedIndex != 5 || Track(1).Anchor != 1) throw new Exception("Second track draft");
        Click(Find(1, Labels.Discard));
        if (Track(0).Anchor != 3 || !Track(0).Visible || Track(0).Locked) throw new Exception("Reposition");
        Click(undo);
        if (Track(0).Anchor != 7) throw new Exception("Caption undo");
        Click(redo);
        if (Track(0).Anchor != 3 || document.ReadCaptions(id).Layout(0).X != .125 ||
            document.ReadCaptions(id).Layout(1).X != 0) throw new Exception("Caption redo");
        timeline.Zoom(2);
        sequenceViewer.Seek(0);
        Click(timeline.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Content is TextBlock { Text: "中文" }));
        if (sequenceViewer.Position != 0) throw new Exception("Caption selection moved the playhead");
        sequenceViewer.Seek(5);
        captionTiming.Playhead.IsChecked = true;
        if (captionStart.Text != "5") throw new Exception("Caption playhead");
        // Find the edit action for the selected cue.
        Button EditButton(string label) => cueEditor.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
        var original = Track(0).Cues.Single();
        VerifyCueTimeline(id, original);
        UpdateLayout();
        effectKind.SelectedIndex = 3;
        FilterEffects();
        if (!captionButtons.All(b => b.IsEnabled && b.IsVisible) || audioTitle.IsVisible || videoTitle.IsVisible)
            throw new Exception("Caption effects filter");
        var external = new DataTransfer();
        external.Add(DataTransferItem.CreateText("slide"));
        var video = new DataTransfer();
        video.Add(DataTransferItem.Create(EffectFormat, new EffectDrag(this, () => { }, false)));
        var slide = new DataTransfer();
        slide.Add(DataTransferItem.Create(EffectFormat, new EffectDrag(this, () => ApplyMotion(CaptionMotion.Slide), true)));
        if (HandleEffect(external, true, true) || HandleEffect(video, true, true) ||
            !HandleEffect(slide, true, false) || document.ReadCaptions(id).Style(0, original.Id).Motion == CaptionMotion.Slide ||
            !HandleEffect(slide, true, true) || document.ReadCaptions(id).Style(0, original.Id).Motion != CaptionMotion.Slide)
            throw new Exception("Caption preset drop");
        Click(undo);
        OpenCaption(original.Id);
        var slideButton = captionButtons.Single(b => Equals(b.Tag, CaptionMotion.Slide));
        var motionBefore = document.ReadCaptions(id).Style(0, original.Id).Motion;
        ClickEffectItem(slideButton);
        UpdateLayout();
        CheckEffectSelected(slideButton, true);
        if (document.ReadCaptions(id).Style(0, original.Id).Motion != motionBefore)
            throw new Exception("Caption single click applied");
        ApplyEffectItem(slideButton);
        UpdateLayout();
        if (document.ReadCaptions(id).Style(0, original.Id).Motion != CaptionMotion.Slide)
            throw new Exception("Caption motion not applied");
        Click(undo);
        OpenCaption(original.Id);
        if (cueText.Text != original.Text || cueStart.Text != "5") throw new Exception("Caption editor");
        cueText.Text = "草稿";
        SuppressEffectOverlay(refresh: true);
        if (originalCue?.Id != original.Id || cueText.Text != "草稿" || !cueEditor.Children.Any())
            throw new Exception("Overlay dismissal discarded the active caption draft");
        Click(undo);
        if (status.Text != Labels.PendingCue || cueText.Text != "草稿") throw new Exception("Lost cue draft");
        try { OpenCaption(original.Id); throw new Exception("Overwrote draft"); }
        catch (InvalidOperationException e) when (e.Message == Labels.PendingCue) {}
        Click(EditButton(Labels.Discard));
        OpenCaption(original.Id);
        UpdateLayout();
        cueStart.Text = "-1";
        Click(EditButton(Labels.UpdateCaption));
        if (Track(0).Cues.Single() != original) throw new Exception("Negative start");
        cueStart.Text = "8";
        cueLength.Text = "10";
        cueText.Text = "改字 🎬";
        title.Text = "Draft sequence";
        Click(EditButton(Labels.UpdateCaption));
        if (Track(0).Cues.Single() != (original with { Text = "改字 🎬", Start = 8, End = 18 }))
            throw new Exception($"Caption revision {status.Text}");
        if (title.Text != "Draft sequence") throw new Exception("Sequence draft lost on cue update");
        ResetSequenceFields(selected!.Value);
        OpenCaption(original.Id);
        UpdateLayout();
        Click(EditButton(Labels.DeleteCaption));
        if (Track(0).Cues.Count != 0) throw new Exception("Delete cue");
        Click(undo);
        Click(undo);
        if (Track(0).Cues.Single() != original) throw new Exception("Undo cue edits");
        // Resolve the active caption dialog.
        Window Dialog()
        {
            if (Avalonia.Application.Current?.ApplicationLifetime is not
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime lifetime)
                throw new Exception("Desktop lifetime missing");
            var dialog = lifetime.Windows.Single(w => w.Title == Labels.CaptionStyle);
            dialog.UpdateLayout();
            return dialog;
        }
        // Accept the edited caption values.
        Button Submit(string label) => Dialog().GetVisualDescendants().OfType<Button>()
            .Single(b => Equals(b.Content, label));
        // Read a stored caption property.
        TextBox Property(string name) => Dialog().GetVisualDescendants().OfType<TextBox>()
            .Single(b => Equals(b.Tag, name));
        Click(Find(0, Labels.CaptionStyle));
        await Task.Delay(40);
        ParameterColorPicker CaptionPicker() => Dialog().GetVisualDescendants().OfType<ParameterColorPicker>()
            .Single(b => Equals(b.Tag,"rgba"));
        var oldWeight = Property("weight").Text;
        Property("weight").Text = "bad";
        Click(Submit(Labels.Apply));
        Property("weight").Text = oldWeight;
        CaptionPicker().Value = new(0,1,0,1);
        Click(Submit(Labels.Apply));
        UpdateLayout();
        if (document.ReadCaptions(id).Style(0).Color != "00FF00FF") throw new Exception("Track style");
        OpenCaption(original.Id);
        UpdateLayout();
        Click(EditButton(Labels.CaptionStyle));
        await Task.Delay(40);
        CaptionPicker().Value = new(2d/3,0,2d/3,1);
        Click(Submit(Labels.Apply));
        if (document.ReadCaptions(id).Style(0, original.Id).Color != "AA00AAFF") throw new Exception("Cue style");
        OpenCaption(original.Id);
        UpdateLayout();
        Click(EditButton(Labels.CaptionStyle));
        await Task.Delay(40);
        Click(Submit(Labels.Inherit));
        if (document.ReadCaptions(id).Style(0, original.Id).Color != "00FF00FF") throw new Exception("Reset style");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "字幕.vtt");
            // Exercise transferring caption data.
            async Task Transfer(Control button, bool cancel = false, int? destination = null, bool? replace = null)
            {
                chooseFile = _ => Task.FromResult<string?>(path);
                if (button is MenuItem command)
                    command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                else Click((Button)button);
                if (cancel) copying!.Cancel();
                if (replace is bool confirmed)
                {
                    for (int i = 0; picking && i < 500 && !OwnedWindows.Any(w => Equals(w.Tag, "export-overwrite")); i++)
                        await Task.Delay(10);
                    var prompt = OwnedWindows.Single(w => Equals(w.Tag, "export-overwrite"));
                    prompt.UpdateLayout();
                    Click(prompt.GetVisualDescendants().OfType<Button>().Single(b =>
                        Equals(b.Tag, confirmed ? "export-overwrite-confirm" : "export-overwrite-cancel")));
                }
                if (destination is int target)
                {
                    for (int i = 0; picking && i < 500 && !OwnedWindows.Any(w => w.Title == Labels.ImportCaptions); i++)
                        await Task.Delay(10);
                    var dialog = TextWindow(Labels.ImportCaptions);
                    var apply = SubmitText(dialog, Labels.Apply);
                    if (target < 0)
                    {
                        if (target == -2)
                        {
                            await Task.Delay(350);
                            if (apply.IsEnabled) throw new Exception("Invalid file accepted");
                        }
                        Click(SubmitText(dialog, Labels.Discard));
                    }
                    else
                    {
                        var tag = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Text == "und");
                        tag.Text = "bad_tag";
                        await Task.Delay(250);
                        if (apply.IsEnabled) throw new Exception("Invalid import language");
                        tag.Text = "fr";
                        dialog.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = target;
                        dialog.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = target > 0;
                        for (int i = 0; !apply.IsEnabled && i < 500; i++) await Task.Delay(10);
                        if (!apply.IsEnabled || tag.IsEnabled != (target == 0)) throw new Exception("Subtitle preview");
                        var rows = dialog.GetVisualDescendants().OfType<ListBox>().Single();
                        if (rows.Items.Count != 1 || !rows.Items[0]!.ToString()!.StartsWith(target == 0 ? "S3 " : "S1 "))
                            throw new Exception("Missing subtitle placement preview");
                        Click(apply);
                    }
                }
                for (int i = 0; picking && i < 500; i++) await Task.Delay(10);
                if (picking) throw new TimeoutException();
                UpdateLayout();
            }
            var exportMenu = ((MenuItem)menu.Items[0]!).Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Local("导出", "Export")));
            var exportItems = exportMenu.Items.OfType<MenuItem>().ToArray();
            if (!exportSubtitleMenu.IsEnabled || exportSubtitleMenu.Items.Count != 2 ||
                SearchCommands().Count(x => exportSubtitleMenu.Items.Contains(x.Command)) != 2 ||
                exportItems.Length != 3 || !exportItems.Contains(exportSubtitleMenu) ||
                !Equals(exportItems[0].Header, Local("序列…", "Sequence…")) ||
                !Equals(exportItems[1].Header, Local("时间线…", "Timeline…")) ||
                !Equals(exportSubtitleMenu.Header, Local("字幕…", "Subtitles…")))
                throw new Exception("Subtitle file menu");
            await Transfer((MenuItem)exportSubtitleMenu.Items[0]!);
            var output = File.ReadAllText(path);
            if (!output.StartsWith("WEBVTT") || !output.Contains(original.Text))
                throw new Exception($"Wrong subtitle output {status.Text}");
            await Transfer(importCaptions, cancel: true);
            if (captionRows.Children.Count != 2 || status.Text != Labels.Cancelled)
                throw new Exception("Import committed after cancellation");
            long unchangedImport = document.Revision;
            await Transfer(importCaptions, destination: -1);
            if (document.Revision != unchangedImport || status.Text != Labels.Cancelled) throw new Exception("Import dialog cancel");
            await Transfer(((MenuItem)menu.Items[0]!).Items.OfType<MenuItem>().Single(x => Equals(x.Header, Labels.ImportCaptions)), destination: 0);
            if (captionRows.Children.Count != 3 || Track(2).Language != "fr" || Track(2).Cues.Single().Text != original.Text ||
                status.Text?.Contains("WebVTT") != true) throw new Exception($"Import failed {status.Text}");
            Click(undo);
            if (captionRows.Children.Count != 2) throw new Exception("Import undo");
            File.WriteAllText(path, "WEBVTT\n\n00:00:10.000 --> 00:00:11.000\nLater\n");
            sequenceViewer.Seek(5);
            await Transfer(importCaptions, destination: 1);
            if (captionRows.Children.Count != 2 || Track(0).Cues.Last().Text != "Later" ||
                Track(0).Cues.Last().Start != (long)Math.Round(10.0 * selected!.Value.FrameRate.Numerator /
                    selected.Value.FrameRate.Denominator) + 5) throw new Exception($"Import offset {status.Text}");
            Click(undo);
            File.WriteAllText(path, "invalid");
            await Transfer(Find(0, Labels.ExportCaptions), replace: false);
            if (File.ReadAllText(path) != "invalid") throw new Exception("Overwritten");
            await Transfer(Find(0, Labels.ExportCaptions), replace: true);
            if (!File.ReadAllText(path).StartsWith("WEBVTT")) throw new Exception("Subtitle overwrite failed");
            File.WriteAllText(path, "invalid");
            await Transfer(importCaptions, destination: -2);
            if (captionRows.Children.Count != 2) throw new Exception("Invalid subtitle accepted");
            string project = Path.Combine(directory.FullName, "字幕.ove");
            document.SaveCopy(project);
            document.Save();
            document.Save();
            if (document.RetainedBackup != null || !File.Exists(project))
                throw new Exception("Repeated project save");
            var moved = project + ".original";
            File.Move(project, moved);
            File.Copy(moved, project);
            try { document.Save(); throw new Exception("Updated an externally replaced file"); }
            catch (IOException) { }
            Console.WriteLine("PROJECT_SAVE_OK");
        }
        finally { chooseFile = ChooseFile; directory.Delete(true); }
        Console.WriteLine("CAPTIONS_OK");
    }

    /// <summary>Exercise multicamera creation and switching.</summary>
    internal async Task VerifyCameras()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        Begin(EditorSession.Create());
        width.Text = "64";
        height.Text = "32";
        Create();
        left.Select(2);
        await cameraWork;
        if (displayedCamera != null || !cameraHint.IsVisible) throw new Exception("Empty multicam state");
        SendKey(cutAngle, Key.D1, KeyModifiers.None);
        left.Select(0);
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_CAMERA_LEFT")!);
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_CAMERA_RIGHT")!);
        left.Select(1);
        UpdateLayout();
        var sources = binSources.ToArray();
        var prior = ActiveSequence;
        CloseSequence();
        UpdateLayout();
        if (!timeline.EmptyDrop.IsEffectivelyVisible || timeline.MatchSource.IsChecked != true)
            throw new Exception("Empty timeline is not ready for a matching drop");
        SelectMedia(sources[0], KeyModifiers.None);
        SelectMedia(sources[1], KeyModifiers.Control);
        var dragData = new DataTransfer();
        dragData.Add(DataTransferItem.Create(MediaFormat, MediaPayload(sources[0], KeyModifiers.None)));
        foreach (var routed in new[] { DragDrop.DragOverEvent, DragDrop.DropEvent })
        {
            var drag = new DragEventArgs(routed, dragData, timeline.EmptyDrop, default, KeyModifiers.None)
                { DragEffects = DragDropEffects.Copy };
            timeline.EmptyDrop.RaiseEvent(drag);
            if (!drag.Handled || drag.DragEffects != DragDropEffects.Copy) throw new Exception("Rejected drop");
        }
        if (selected is not { } drop || drop.Id == prior.Id || drop.Width != sources[0].Width ||
            !drop.FrameRate.Equals(sources[0].Rate) || document.Length(drop.Id).Numerator == 0)
            throw new Exception("Missing matched sequence: " + status.Text);
        int Pictures() => document.Tracks(ActiveSequence.Id).Where(t => t.Media == TrackMedia.Video)
            .SelectMany(t => t.Blocks).Count(b => b.IsClip);
        if (Pictures() != 2) throw new Exception("Drag lost a selected video");
        Change(document.Undo);
        CloseSequence();
        SelectAllMedia(true);
        AppendSelectedMedia();
        if (Pictures() != 2) throw new Exception("Append lost a selected video");
        Change(document.Undo);
        if (ActiveSequence != prior || document.Sequences.Count != 1 || binSources.Count != 2)
            throw new Exception("Drop damaged original sequence");
        SendKey(this, Key.N, KeyModifiers.Control | KeyModifiers.Shift);
        var createDialog = OwnedWindows.Single(w => w.Title == Labels.Create);
        createDialog.UpdateLayout();
        createDialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (ActiveSequence.Id == prior.Id || ActiveSequence.Name == prior.Name) throw new Exception("Manual sequence");
        Change(document.Undo);
        Console.WriteLine("SEQUENCE_DROP_OK");
        bool previousGrid = gridMedia;
        Change(() => document.NewFolder("Test bin"));
        foreach (bool grid in new[] { false, true })
        {
            SetBrowser(grid);
            UpdateLayout();
            var folderEntry = folderButtons.Single();
            ClickEffectItem(folderEntry.Value);
            if (chosenFolder != folderEntry.Key || bins.SelectedIndex != 0)
                throw new Exception("Single click entered folder");
            DoubleClickEffectItem(folderEntry.Value);
            if ((bins.SelectedItem as Folder)?.Id != folderEntry.Key)
                throw new Exception("Double click did not open folder");
            bins.SelectedIndex = 0;
            UpdateLayout();
            var asset = sources.First(s => s.Id != sourceViewer.Id);
            var fileButton = mediaButtons[asset.Id];
            ClickEffectItem(fileButton);
            if (!mediaSelection.Contains(asset.Id) || sourceViewer.Id == asset.Id)
                throw new Exception("Single click opened media");
            DoubleClickEffectItem(fileButton);
            if (sourceViewer.Id != asset.Id) throw new Exception("Double click did not open media");
            left.Select(1);
        }
        Change(document.Undo);
        SetBrowser(previousGrid);
        Console.WriteLine("BROWSER_ACTIVATION_OK");
        SetLightTheme(true);
        if (mediaButtons.Values.Any(b => b.Background != Panels.Surface && b.Background != Panels.Accent) ||
            timeline.ruler.Background != Panels.Surface) throw new Exception("Stale browser or ruler theme");
        SetLightTheme(false);
        UpdateLayout();
        if (mediaButtons.Count != 2 || rows.GetVisualDescendants().OfType<CheckBox>().Any())
            throw new Exception("Unexpected project browser selection controls");
        SelectMedia(sources[0], KeyModifiers.None);
        SelectMedia(sources[1], KeyModifiers.Control);
        if (mediaSelection.Count != 2) throw new Exception("Add to selection");
        if (mediaButtons.Values.Any(b => b.Resources["ButtonBackgroundPointerOver"] != Panels.PrimaryHover))
            throw new Exception("Hover obscures multi-selection");
        SelectMedia(sources[1], KeyModifiers.Control);
        if (mediaSelection.Count != 1) throw new Exception("Remove from selection");
        if (mediaButtons[sources[1].Id].Resources["ButtonBackgroundPointerOver"] != Panels.ControlHover)
            throw new Exception("Deselected media retained its selection hover");
        CreateCameras();
        var invalidSelection = OwnedWindows.Single();
        invalidSelection.UpdateLayout();
        if (invalidSelection.Title != Labels.CreateCameras || !invalidSelection.IsVisible ||
            !invalidSelection.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                t.Text == Local("请在项目中选择至少两段视频", "Select at least two videos in Project, without audio-only files")))
            throw new Exception("Missing camera selection feedback");
        invalidSelection.GetVisualDescendants().OfType<Button>().Single()
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var tile = mediaButtons[sources[0].Id];
        if (!tile.Focus()) throw new Exception("Media focus");
        SendKey(tile, Key.OemPeriod, KeyModifiers.None);
        if (document.Length(ActiveSequence.Id).Numerator != 0) throw new Exception("Bin shortcut overwrote the timeline");
        SendKey(tile, Key.C, KeyModifiers.None);
        if (timeline.ToolKey != Key.C) throw new Exception("Global razor");
        timeline.SelectTool(Key.V);
        foreach (var key in new[] { Key.OemPeriod, Key.OemComma })
        {
            split.Focus();
            SendKey(split, key, KeyModifiers.None);
            var seq = ActiveSequence;
            long length = FrameTime.Count(document.Length(seq.Id), seq.FrameRate);
            split.Focus();
            SendKey(split, key, KeyModifiers.None);
            if (length == 0 || FrameTime.Count(document.Length(seq.Id), seq.FrameRate) != 2 * length)
                throw new Exception($"Successive source edits {key} {length} {status.Text}");
            Change(() => document.Undo());
            Change(() => document.Undo());
        }
        tile = mediaButtons[sources[0].Id];
        tile.Focus();
        SendKey(tile, Key.A);
        if (mediaSelection.Count != 2) throw new Exception("Select all media");
        SendKey(tile, Key.A, KeyModifiers.Control | KeyModifiers.Shift);
        if (mediaSelection.Count != 0) throw new Exception("Deselect media");
        SelectMedia(sources[0], KeyModifiers.None);
        SelectMedia(sources[1], KeyModifiers.Shift);
        if (!SelectedSources().SequenceEqual(sources)) throw new Exception("Media range order");
        // Exercise the keyboard path with no other clips or sequence duration left.
        AppendMedia(sources[0]);
        timeline.SelectClips(true);
        timeline.Focus();
        SendKey(timeline, Key.Delete, KeyModifiers.None);
        if (document.Length(ActiveSequence.Id).Numerator != 0 ||
            document.Tracks(ActiveSequence.Id).SelectMany(t => t.Blocks).Any(b => b.IsClip))
            throw new Exception($"Delete last timeline clip: {status.Text}");
        Change(document.Undo);
        Change(document.Undo);
        SelectAllMedia(true);
        // Accept the synchronization wizard for the fixture.
        async Task AcceptCameraWizard()
        {
            var wizard = OwnedWindows.Single(w => w.Title == Labels.CreateCameras);
            for (int i = 0; i < 80 && !wizard.GetVisualDescendants().OfType<Button>().Any(b => b.IsDefault && b.IsEnabled); i++)
                await Task.Delay(15);
            wizard.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault && b.IsEnabled)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await cameraWork;
        }
        var destination = document.Tracks(ActiveSequence.Id).First(t => t.Media == TrackMedia.Video && t.Index == 1);
        PlaceSelection(SelectedSources(), destination.Id, 3);
        var placed = document.Tracks(ActiveSequence.Id).Single(t => t.Id == destination.Id).Blocks;
        if (placed.Count != 2 || FrameTime.Count(placed[0].Start, ActiveSequence.FrameRate) != 3 ||
            !placed[0].End.Equals(placed[1].Start)) throw new Exception("Multi-source drop order");
        Change(() => document.Undo());
        if (document.Length(ActiveSequence.Id).Numerator != 0) throw new Exception("Group undo");
        mediaButtons[sources[1].Id].ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, Labels.CreateCameras))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await AcceptCameraWizard();
        if (displayedCamera?.Current != 0 || angleButtons.Children.Count != 2)
            throw new Exception($"Grid creation failed {status.Text}");
        var cameraHost = ActiveSequence;
        int originalSequences = document.Sequences.Count;
        int originalBlocks = timeline.BlockCount;
        AppendMedia(sources[0]);
        SelectAllMedia(true);
        long nonemptyHistory = EditHistory.Position;
        CreateCameras();
        await AcceptCameraWizard();
        if (document.Sequences.Count != originalSequences + 2 || selected == null || selected.Value.Id == cameraHost.Id ||
            EditHistory.Position != nonemptyHistory + 1)
            throw new Exception("Nonempty sequence did not get one grouped camera destination");
        if (selected.Value.Width != cameraHost.Width || selected.Value.Height != cameraHost.Height ||
            !selected.Value.FrameRate.Equals(cameraHost.FrameRate) || selected.Value.Interlaced != cameraHost.Interlaced)
            throw new Exception("Camera destination did not inherit the active sequence format");
        Fill(cameraHost);
        Change(document.Undo);
        if (document.Sequences.Count != originalSequences || EditHistory.Position != nonemptyHistory)
            throw new Exception("Camera destination and grid did not undo together");
        Change(document.Undo);
        if (timeline.BlockCount != originalBlocks) throw new Exception("Camera regression changed the original host");
        Fill(null);
        SelectAllMedia(true);
        long absentHistory = EditHistory.Position;
        CreateCameras();
        await AcceptCameraWizard();
        if (document.Sequences.Count != originalSequences + 2 || selected == null ||
            EditHistory.Position != absentHistory + 1)
            throw new Exception("Missing sequence did not get one grouped camera destination");
        if (selected.Value.Width != sources[0].Width || selected.Value.Height != sources[0].Height ||
            !selected.Value.FrameRate.Equals(sources[0].Rate))
            throw new Exception("Camera destination did not inherit the source format");
        Fill(cameraHost);
        Change(document.Undo);
        if (document.Sequences.Count != originalSequences || EditHistory.Position != absentHistory)
            throw new Exception("Source-format camera destination did not undo together");
        sequenceViewer.Seek(0);
        await cameraWork;
        await sequenceViewer.Pending;
        for (int i = 0; i < 100 && (!mosaic!.Presented || !sequenceViewer.Presented); i++)
        {
            await Task.Delay(40);
            mosaic!.RequestFeedback();
            sequenceViewer.RequestFeedback();
        }
        if (!mosaic!.Presented || !sequenceViewer.Presented) throw new Exception("Camera grid not presented");
        if (Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") == "private")
        {
            if (timeline.BlockCount != 2) throw new Exception("Missing AFV clip");
            sequenceViewer.PlayRange(1, 29);
            var range = transport.PlaybackRange;
            for (int i = 0; i < 150 && sequenceViewer.Position < 9; i++) await Task.Delay(20);
            if (transport.Active != sequenceViewer || transport.Queued <= 0) throw new Exception("Camera playback stalled");
            long cut = transport.ClockFrame;
            cutAngle.IsChecked = true;
            ((Button)angleButtons.Children[1]).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (transport.Active != sequenceViewer || transport.PlaybackRange != range) throw new Exception("Switch lost playback range");
            await transport.Completion.WaitAsync(TimeSpan.FromSeconds(8));
            await cameraWork;
            if (sequenceViewer.Position != 28 || displayedCamera?.Current != 1 || transport.Queued != 0)
                throw new Exception($"Camera switch playback {sequenceViewer.Position} {status.Text}");
            var seq = selected!.Value;
            if (cut < 1 || timeline.BlockCount != 4 ||
                document.CameraAt(seq.Id, SequenceTime(seq, cut - 1))?.Current != 0 ||
                document.CameraAt(seq.Id, SequenceTime(seq, cut))?.Current != 1)
                throw new Exception($"Camera cut missed playback clock {cut}");
            // Switch again before the final partial frame drains. Do not replay from frame zero.
            cutAngle.IsChecked = false;
            sequenceViewer.ResumeAt(29, 47900);
            SelectAngle(0, shortcut: true);
            if (sequenceViewer.Position != 29 || transport.ClockSample != 47900 ||
                transport.Active != sequenceViewer || document.CameraAt(seq.Id, SequenceTime(seq, 29))?.Current != 0)
                throw new Exception("Final frame switch restarted playback");
            sequenceViewer.Pause();
            await transport.Completion;
            Console.WriteLine("CAMERA_PLAYBACK_OK");
            return;
        }
        if (cutAngle.Content as string != (TestChinese ? "切换时切割" : "Cut on switch")) throw new Exception("Camera language");
        right.Select(4);
        UpdateLayout();
        if (!title.Focus()) throw new Exception("Camera test focus");
        SendKey(title, Key.D2, KeyModifiers.None);
        if (displayedCamera.Current != 0) throw new Exception("Numeric input escaped field");
        if (!cutAngle.Focus()) throw new Exception("Camera switch focus");
        SendKey(cutAngle, Key.D9, KeyModifiers.None);
        SendKey(cutAngle, Key.D1, KeyModifiers.None);
        if (displayedCamera.Current != 0) throw new Exception("Unused cell changed angle");
        SendKey(cutAngle, Key.D2, KeyModifiers.None);
        SendKey(cutAngle, Key.D1, KeyModifiers.None);
        if (document.CameraAt(selected!.Value.Id, new(0, 1))?.Current != 0)
            throw new Exception("Rapid shortcut lost while rebuilding grid");
        SendKey(cutAngle, Key.D2, KeyModifiers.None);
        await cameraWork;
        // A switch keeps the host intact. A cut splits both picture and
        // follow-video audio when the input fixtures include sound.
        int hostBlocks = sources.All(item => item.HasAudio) ? 2 : 1;
        if (displayedCamera?.Current != 1 || timeline.BlockCount != hostBlocks)
            throw new Exception($"Camera shortcut failed {status.Text}");
        sequenceViewer.Seek(1);
        await cameraWork;
        cutAngle.IsChecked = false;
        SendKey(cutAngle, Key.D1, KeyModifiers.None);
        await cameraWork;
        if (timeline.BlockCount != 2 * hostBlocks) throw new Exception("Number shortcut did not cut");
        SendKey(cutAngle, Key.Z);
        await cameraWork;
        cutAngle.IsChecked = true;
        SendKey(cutAngle, Key.D1, KeyModifiers.Control);
        await cameraWork;
        if (displayedCamera?.Current != 0 || timeline.BlockCount != hostBlocks)
            throw new Exception("Ctrl+angle must switch without a cut");
        SendKey(cutAngle, Key.Z);
        await cameraWork;
        if (displayedCamera?.Current != 1) throw new Exception("Undo no-cut switch");
        mosaic.UpdateLayout();
        var screen = mosaic.Children.OfType<Border>().Single();
        var point = screen.TranslatePoint(new(screen.Bounds.Width * .25, screen.Bounds.Height * .5), this)
            ?? throw new Exception("Detached grid");
        using var pointer = new Pointer(2, PointerType.Mouse, true);
        // Trigger the selected camera action.
        void Click(RawInputModifiers button, PointerUpdateKind kind) =>
            screen.RaiseEvent(new PointerPressedEventArgs(screen, pointer, this, point, 0,
                new(button, kind), KeyModifiers.None, 1));
        Click(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
        if (timeline.BlockCount != hostBlocks) throw new Exception("Right click cut");
        Click(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        await cameraWork;
        if (displayedCamera?.Current != 0 || timeline.BlockCount != 2 * hostBlocks) throw new Exception("Cut on switch failed");
        SendKey(cutAngle, Key.Z);
        await cameraWork;
        if (displayedCamera?.Current != 1 || timeline.BlockCount != hostBlocks) throw new Exception("Camera cut undo");
        sequenceViewer.Seek(0);
        sequenceViewer.Seek(1);
        left.Select(0);
        await cameraWork;
        if (mosaic.Displayed || displayedCamera != null) throw new Exception("Stale camera mosaic after hide");
        split.Focus();
        SendKey(split, Key.A);
        SendKey(split, Key.D1, KeyModifiers.Control);
        if (document.CameraAt(ActiveSequence.Id, SequenceTime(ActiveSequence, 1))?.Current != 0 || timeline.BlockCount != hostBlocks)
            throw new Exception($"Selected multicam no-cut switch {status.Text}");
        SendKey(split, Key.Z);
        left.Select(2);
        await cameraWork;
        if (displayedCamera?.Current != 1) throw new Exception("Camera tab did not refresh");
        Console.WriteLine("CAMERAS_OK");
    }

    /// <summary>Exercise project library management from the hub.</summary>
    internal async Task VerifyLibrary()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        string path = Path.Combine(Path.GetTempPath(), "项目库.db");
        byte[] before = File.ReadAllBytes(path);
        var cancelled = LoadLibrary(path);
        SendKey(this, Key.Escape, KeyModifiers.None);
        await cancelled;
        if (library != null || status.Text != Labels.Cancelled) throw new Exception("Library cancel");
        chooseFile = _ => Task.FromResult<string?>(path);
        SendKey(this, Key.L);
        for (int i = 0; i < 200 && picking; i++) await Task.Delay(20);
        chooseFile = ChooseFile;
        if (picking) throw new Exception("Library shortcut stalled");
        ReleaseLibrary();
        await RestoreLibrary();
        if (library == null || File.ReadAllText(LastLibrary) != path) throw new Exception("Library restart failed");
        var expectedProjects = library.Projects.ToArray();
        ReleaseLibrary();
        var oldConfig = Environment.GetEnvironmentVariable("QUERCUS_CONFIG_DIR");
        string config = Directory.CreateTempSubdirectory("oak-default-library-").FullName;
        try
        {
            var empty = Path.Combine(config, "fresh", "library.db");
            Environment.SetEnvironmentVariable("QUERCUS_CONFIG_DIR", Path.GetDirectoryName(empty));
            Directory.CreateDirectory(Path.GetDirectoryName(empty)!);
            File.WriteAllText(empty + "-wal", "preserve");
            await RestoreLibrary(useDefault: true);
            if (File.Exists(empty) || File.ReadAllText(empty + "-wal") != "preserve" || File.ReadAllText(LastLibrary) != path)
                throw new Exception("Orphaned WAL ignored");
            File.Delete(empty + "-wal");
            await RestoreLibrary(useDefault: true);
            if (library?.Projects.Count != 0 || File.ReadAllText(LastLibrary) != empty)
                throw new Exception($"First default library failed {status.Text}");
            try { EditorSession.CreateEmptyLibrary(empty); throw new Exception("Overwrote default"); }
            catch (IOException) { }
            ReleaseLibrary();
            await RestoreNewProjectLibrary();
            if (targetLibrary?.Path != empty) throw new Exception("New project lost remembered library");
            await RestoreNewProjectLibrary();
            ReleaseLibrary();
            File.Delete(LastLibrary);
            await RestoreNewProjectLibrary();
            if (targetLibrary?.Path != empty) throw new Exception("New project lost default library");
            ReleaseLibrary();
            File.Copy(path, Path.Combine(config, "library.db"));
            // The closed test fixture can still have committed pages in its WAL.
            if (File.Exists(path + "-wal")) File.Copy(path + "-wal", Path.Combine(config, "library.db-wal"));
            var testPaths = OakPaths.Unix(config, _ => null) with { Config = config };
            Directory.CreateDirectory(testPaths.State);
            File.WriteAllText(Path.Combine(testPaths.State, "last-library"), Path.Combine(config, "library.db"));
            if (testPaths.Migrate(new(0, 6)).Count > 0) throw new Exception("Library migration failed");
            if (File.ReadAllText(Path.Combine(testPaths.State, "last-library")) != testPaths.Library)
                throw new Exception("Fresh migration did not redirect the source");
            await RestoreLibrary(explicitPath: Path.Combine(config, "library.db"));
            if (targetLibrary?.Path != Path.Combine(config, "library.db") || picking || !shellBody.IsEnabled)
                throw new Exception("Could not reopen legacy database " + status.Text);
            ReleaseLibrary();
            using (var migrated = await LibrarySnapshot.CreateAsync(testPaths.Library))
                if (expectedProjects.Length == 0 || !expectedProjects.SequenceEqual(migrated.Projects)) throw new Exception("Missing migrated WAL rows");
            Environment.SetEnvironmentVariable("QUERCUS_CONFIG_DIR", config);
            File.WriteAllText(LastLibrary, Path.Combine(config, "missing.db"));
            await RestoreLibrary();
            if (library == null || projects.Children.Count != 2) throw new Exception($"Default database fallback failed {status.Text} {projects.Children.Count}");
            RememberLibrary(path);
            await RestoreLibrary(useDefault: true);
            if (File.ReadAllText(LastLibrary) != Path.Combine(config, "library.db") || library == null)
                throw new Exception("Default library did not replace previous choice");
            string destination = targetLibrary!.Path;
            var stored = library.Projects.Single();
            await WriteLibrary(destination, "new", "项目库测试");
            if (library?.Projects.Count != 2 || !library.Projects.Any(p => p.Name == "项目库测试"))
                throw new Exception($"Project creation failed {status.Text}");
            await WriteLibrary(destination, "duplicate", stored.Uuid);
            if (library?.Projects.Count != 3) throw new Exception($"Project duplication failed {status.Text}");
            using (var sample = EditorSession.Create())
            {
                sample.CreateSequence("Import");
                string ove = Path.Combine(config, "源.ove");
                sample.Save(ove);
                chooseFile = _ => Task.FromResult<string?>(ove);
                await ImportLibrary(destination);
                chooseFile = ChooseFile;
                if (library?.Projects.Count != 4) throw new Exception($"Import failed {status.Text}");
                await WriteLibrary(destination, "copy", "Snapshot", sample.CaptureOve());
                if (library?.Projects.Count != 5 || !library.Projects.Any(p => p.Name == "Snapshot"))
                    throw new Exception($"Copy failed {status.Text}");
            }
            string rowId = library.Projects.Single(p => p.Name == "Snapshot").Uuid;
            // Resolve actions for a library row.
            void RowMenu(int action)
            {
                int i = library!.Projects.ToList().FindIndex(p => p.Uuid == rowId);
                var button = (Button)projects.Children[i + 1];
                ((MenuItem)button.ContextMenu!.Items[action]!).RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            }
            // Locate the confirmation action in the active dialog.
            void ConfirmButton(bool primary)
            {
                var modal = OwnedWindows.Single();
                modal.UpdateLayout();
                modal.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault == primary)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            RowMenu(5);
            await (opening ?? throw new Exception("Details not requested"));
            var details = (Button)projects.Children[library.Projects.ToList().FindIndex(p => p.Uuid == rowId) + 1];
            var item = projectRows.Single(row => row.Button == details);
            if (item.Summary is not string text || !item.Name.StartsWith("Snapshot", StringComparison.Ordinal) ||
                !text.Contains("00:00:00") || !text.Contains(Labels.Translate("manager.col.tracks", "Tracks")))
                throw new Exception($"Missing project stats {status.Text}");
            UpdateLayout();
            if (projectRows.Any(row => row.Button.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text?.Contains(row.Uuid) == true) || ToolTip.GetTip(row.Button)?.ToString()?.Contains(row.Uuid) == true))
                throw new Exception("Project UUID shown");
            if (item.Modified == null || !item.Button.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == DateTimeOffset.FromUnixTimeSeconds(item.Modified.Value).ToLocalTime().ToString("yyyy-MM-dd  HH:mm")))
                throw new Exception("Missing modification time");
            // Exercise visible actions after a reorder and a filter. The
            // snapshot index no longer coincides with the visual row.
            // Activate a manager control.
            static void PressHub(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            foreach (string sensitive in new[] { "quercusdb+pg://alice:private@[::1]:5432/db?token=private", "host=local;password=private", "https://alice:private@example.org/db" })
                if (SafeLibraryDisplay(sensitive).Contains("private")) throw new Exception("Library credential exposed");
            if (SafeLibraryDisplay("  ") != "") throw new Exception("Empty library label");
            // Exercise keyboard navigation between projects.
            void NavigateProjects()
            {
                UpdateLayout();
                var first = visibleProjectRows[0];
                var before = opening;
                using var mouse = new Pointer(75, PointerType.Mouse, true);
                first.Button.RaiseEvent(new PointerPressedEventArgs(first.Button, mouse, this,
                    first.Button.TranslatePoint(new Point(8, 8), this)!.Value, 0,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                if (selectedProject != first || opening != before) throw new Exception("Single click opened a project");
                int stride = projectGridLayout ? projects.Columns : 1;
                // Advance the current project selection.
                void Step(Key key, int expected)
                {
                    SendKey(selectedProject!.Button, key, KeyModifiers.None);
                    if (selectedProject != visibleProjectRows[expected]) throw new Exception($"Project navigation {key}");
                }
                Step(Key.Space, 0);
                Step(Key.Left, 0);
                Step(Key.Right, 1);
                Step(Key.Left, 0);
                Step(Key.Down, Math.Min(stride, 4));
                Step(Key.Up, 0);
                Step(Key.End, 4);
                Step(Key.Home, 0);
                Step(Key.F6, 0);
                SendKey(first.Button, Key.Right, KeyModifiers.Shift);
                if (selectedProject != first) throw new Exception("Modified arrow changed project");
            }
            NavigateProjects();
            PressHub(projectGridMode);
            NavigateProjects();
            foreach (int order in new[] { 1, 2 })
            {
                projectSort.SelectedIndex = order;
                UpdateLayout();
                var names = visibleProjectRows.Select(r => r.Name).ToList();
                var comparer = StringComparer.CurrentCultureIgnoreCase;
                if (names.Count != 5 || !names.SequenceEqual(order == 1
                    ? names.OrderBy(n => n, comparer) : names.OrderByDescending(n => n, comparer)))
                    throw new Exception("Project sorting");
            }
            projectSearch.Text = "missing-" + rowId;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (projectDelete.IsEnabled || projectRename.IsEnabled || visibleProjectRows.Count != 0)
                throw new Exception("Empty project search retained actions");
            projectSearch.Text = rowId;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (!projectGridLayout || selectedProject?.Uuid != rowId || visibleProjectRows.Count != 1)
                throw new Exception("Filtered project identity");
            SendKey(selectedProject!.Button, Key.F2, KeyModifiers.None);
            ConfirmButton(false);
            PressHub(projectRename);
            OwnedWindows.Single().UpdateLayout();
            OwnedWindows.Single().GetVisualDescendants().OfType<TextBox>().Single().Text = "测试改名 🎞";
            ConfirmButton(true);
            await opening!;
            if (library!.Projects.Single(p => p.Uuid == rowId).Name != "测试改名 🎞")
                throw new Exception("Library rename " + status.Text);
            projectSearch.Text = "";
            projectSort.SelectedIndex = 0;
            PressHub(projectListMode);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (projectGridLayout || visibleProjectRows.Count != 5) throw new Exception("Project list restore");
            Console.WriteLine("PROJECT_HUB_OK");
            string exported = Path.Combine(config, "导出.ove");
            chooseFile = _ => Task.FromResult<string?>(exported);
            RowMenu(2);
            await opening!;
            using (var check = EditorSession.RestoreOve(File.ReadAllBytes(exported)))
                if (check.VideoSequences().Single().Name != "Import") throw new Exception("Library export");
            File.WriteAllText(exported, "previous");
            RowMenu(2);
            ConfirmButton(true);
            await opening!;
            if (File.ReadAllText(exported) != "previous") throw new Exception("Cancelled library replacement");
            RowMenu(2);
            ConfirmButton(false);
            await opening!;
            using (var check = EditorSession.RestoreOve(File.ReadAllBytes(exported)))
                if (check.VideoSequences().Single().Name != "Import") throw new Exception("Library overwrite");
            chooseFile = ChooseFile;
            SelectProject(visibleProjectRows.Single(r => r.Uuid == rowId));
            PressHub(projectDelete);
            await opening!;
            ConfirmButton(true);
            if (!library.Projects.Any(p => p.Uuid == rowId)) throw new Exception("Default must cancel deletion");
            RowMenu(3);
            await opening!;
            ConfirmButton(false);
            await opening!;
            if (library!.Projects.Count != 4 || library.Projects.Any(p => p.Uuid == rowId) ||
                !library.Projects.Contains(stored)) throw new Exception("Delete wrong row " + status.Text);
            var backups = Directory.GetFiles(Path.Combine(WorkspaceState, "library-backups"), "*.db");
            if (backups.Length < 6) throw new Exception("Missing backups");
            File.Move(destination, destination + ".old");
            File.Copy(path, destination);
            await WriteLibrary(destination, "new", "Wrong target");
            if (library?.Projects.Count != 4 || status.Text?.Contains("replaced") != true)
                throw new Exception($"Replacement not detected {status.Text}");
            Console.WriteLine("LIBRARY_COMMANDS_OK");
            ReleaseLibrary();
        }
        finally
        {
            Environment.SetEnvironmentVariable("QUERCUS_CONFIG_DIR", oldConfig);
            RememberLibrary(path);
            Directory.Delete(config, true);
        }
        await RestoreLibrary();
        if (projects.Children.Count != 2 || projects.Children[1] is not Button button ||
            AutomationProperties.GetName(button) is not string label || !label.StartsWith("项目 🎬", StringComparison.Ordinal))
            throw new Exception("Library entry missing");
        ((MenuItem)button.ContextMenu!.Items[4]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await (opening ?? throw new Exception("Independent copy did not start loading"));
        if (document == null || !document.ProjectName.StartsWith("项目 🎬", StringComparison.Ordinal) || HasWriterLease || library != null || !before.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
            throw new Exception("Explicit independent copy failed");
        Create();
        if (document.Sequences.Count != 1) throw new Exception("Library copy is not editable");
    }

    /// <summary>Verify recovery through the workspace UI.</summary>
    internal void VerifyRecovery()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        VerifyMenuLanguage();
        var journals = RecoveryJournal.Find(recovery).ToArray();
        if (journals.Length != 1)
            throw new Exception("Run the media smoke case first in the same isolated profile to create one recovery journal.");
        Begin(RecoveryJournal.Recover(recovery, journals[0]));
        if (!document.Sequences.Any(seq => seq.Name == "关窗前") || EditHistory.CanUndo)
            throw new Exception("Last edit not restored or history leaked");
    }
}

internal sealed partial class Workspace
{
    private const string EnvironmentMarker = "Oak environment at request start (JSON): ";

    /// <summary>Extract environment context from a captured model request.</summary>
    private static string RequestEnvironmentText(System.Text.Json.Nodes.JsonNode json)
    {
        var system = json["messages"]![0]!;
        if (system["role"]!.GetValue<string>() != "system" ||
            system["content"]!.GetValue<string>() is not string content)
            throw new Exception("Missing system environment");
        int at = content.IndexOf(EnvironmentMarker, StringComparison.Ordinal);
        if (at < 0) throw new Exception("Missing assistant environment");
        return content[(at + EnvironmentMarker.Length)..];
    }

    /// <summary>Assert that excluded metadata is absent from the request.</summary>
    private static void RequireNoEnvironmentMetadata(System.Text.Json.Nodes.JsonNode json)
    {
        var metadata = System.Text.Json.Nodes.JsonNode.Parse(RequestEnvironmentText(json));
        if (metadata is not System.Text.Json.Nodes.JsonObject entries || entries.Count != 0)
            throw new Exception("Ungranted environment metadata");
    }

    private sealed class ChatFixture : HttpMessageHandler
    {
        /// <summary>Keep the shared test handler alive across client disposal.</summary>
        protected override void Dispose(bool disposing) { }
        internal int Count;
        internal string ProjectName = "";
        internal string[] TrackKinds = [];
        internal string FootagePath = "";
        internal ulong? Cut;
        internal bool Mark;
        internal int AutoRound;
        internal int EmptyRound;
        internal ulong AutoSource;
        internal bool HoldNoTools;
        internal string SentMessages = "";
        internal bool FailNext;
        internal bool SimpleReply;
        /// <summary>Read advertised tools from the captured payload.</summary>
        private static string[] ToolNames(System.Text.Json.Nodes.JsonNode json, out bool requestAccess)
        {
            var names = json["tools"]?.AsArray()
                .Select(t => t!["function"]!["name"]!.GetValue<string>()).ToArray() ?? [];
            requestAccess = names.Contains("request_access");
            return names.Where(name => name != "request_access").ToArray();
        }
        /// <summary>Record the request and supply the scripted response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!;
            SentMessages = json["messages"]!.ToJsonString();
            Count++;
            if (EmptyRound > 0)
            {
                await Task.Yield();
                if (json["messages"]![0]!["role"]!.GetValue<string>() != "system" ||
                    json.ToJsonString().Contains("data:image/png;base64,") ||
                    json["tools"]?.AsArray().Any(t => t!["function"]!["name"]!.GetValue<string>() == "timeline_get") != true)
                    throw new Exception("Empty sequence did not retain autonomous tools without images");
                string reply = EmptyRound++ switch
                {
                    1 => """{"choices":[{"message":{"tool_calls":[{"id":"empty","type":"function","function":{"name":"timeline_get","arguments":"{}"}}]}}]}""",
                    _ => """{"choices":[{"message":{"content":"Empty timeline ok"}}]}"""
                };
                return new HttpResponseMessage { Content = new StringContent(reply) };
            }
            if (AutoRound > 0)
            {
                await Task.Yield();
                if (json["messages"]![0]!["role"]!.GetValue<string>() != "system")
                    throw new Exception("Missing autonomous mode");
                if (AutoRound == 1 && !json["messages"]!.AsArray().Any(m =>
                    m?["role"]?.GetValue<string>() == "assistant" &&
                    m["content"]?.GetValue<string>()?.Contains("重试成功") == true))
                    throw new Exception("Autonomous request missing previous chat reply");
                if (!json["tools"]!.AsArray().Any(t => t!["function"]!["name"]!.GetValue<string>() == "transcribe_media"))
                    throw new Exception("Speech tools missing after explicit consent");
                if (AutoRound == 6 && json["messages"]!.AsArray().Last()!.ToJsonString().Split("data:image/png;base64,").Length != 3)
                    throw new Exception("Missing autonomous preview");
                string reply = AutoRound++ switch
                {
                    1 => """{"choices":[{"message":{"tool_calls":[{"id":"q","type":"function","function":{"name":"timeline_get","arguments":"{}"}}]}}]}""",
                    2 or 3 => """{"choices":[{"message":{"tool_calls":[{"id":"a","type":"function","function":{"name":"track_add","arguments":"{\"kind\":\"audio\"}"}}]}}]}""",
                    5 => """{"choices":[{"message":{"tool_calls":[{"id":"p","type":"function","function":{"name":"preview_frame","arguments":"{\"time\":0}"}},{"id":"f","type":"function","function":{"name":"preview_frame","arguments":"{\"footage\":\"SOURCE\",\"frame\":5}"}}]}}]}""".Replace("SOURCE", AutoSource.ToString()),
                    4 => """{"choices":[{"message":{"tool_calls":[{"id":"v","type":"function","function":{"name":"timeline_get","arguments":"{}"}}]}}]}""",
                    _ => """{"choices":[{"message":{"content":"Done"}}]}"""
                };
                return new HttpResponseMessage { Content = new StringContent(reply) };
            }
            if (FailNext)
            {
                FailNext = false;
                throw new HttpRequestException("HTTP 503", null, System.Net.HttpStatusCode.ServiceUnavailable);
            }
            if (SimpleReply)
            {
                SimpleReply = false;
                return new HttpResponseMessage { Content = new StringContent("""{"choices":[{"message":{"content":"重试成功"}}]}""") };
            }
            if (Count == 1)
            {
                var content = json["messages"]![1]!["content"]!.AsArray();
                if (json["stream"]?.GetValue<bool>() != true ||
                    !content.Any(p => p!["image_url"]?["url"]?.GetValue<string>().StartsWith("data:image/png;base64,iVBOR") == true))
                    throw new Exception("Missing vision context");
                string environmentText = RequestEnvironmentText(json);
                var environment = System.Text.Json.Nodes.JsonNode.Parse(environmentText)!;
                var project = environment["project"]!;
                var tracks = project["active_sequence"]!["tracks"]!.AsArray();
                var effects = environment["effects"]!;
                var footage = environment["media"]!["items"]!.AsArray().Single();
                string folder = Path.GetDirectoryName(FootagePath) ?? "";
                if (project["name"]!.GetValue<string>() != ProjectName ||
                    !tracks.Select(t => t!["kind"]!.GetValue<string>()).SequenceEqual(TrackKinds) ||
                    effects["count"]!.GetValue<int>() != Quercus.EditorSession.NodeTypes().Count ||
                    !effects["categories"]!.AsArray().Any(c => c!["name"]!.GetValue<string>() == "Color") ||
                    footage!["name"]!.GetValue<string>() != Path.GetFileName(FootagePath) ||
                    environmentText.Contains(FootagePath, StringComparison.Ordinal) ||
                    folder.Length != 0 && environmentText.Contains(folder, StringComparison.Ordinal))
                    throw new Exception("Assistant environment metadata");
                var names = ToolNames(json, out bool requestAccess);
                if (!requestAccess || names.Length != 6) throw new Exception("Missing tools");
                return new HttpResponseMessage { Content = new StringContent("""
                    {"choices":[{"message":{"tool_calls":[
                      {"id":"1","type":"function","function":{"name":"timeline_get","arguments":"{}"}},
                      {"id":"2","type":"function","function":{"name":"media_list","arguments":"{}"}},
                      {"id":"3","type":"function","function":{"name":"effect_types","arguments":"{}"}},
                      {"id":"4","type":"function","function":{"name":"project_info","arguments":"{}"}}
                    ]}}]}
                    """) };
            }
            if (Count == 2)
            {
                var messages = json["messages"]!.AsArray().Skip(1).ToArray();
                var types = System.Text.Json.Nodes.JsonNode.Parse(messages[4]!["content"]!.GetValue<string>())!["effects"]!.AsArray();
                if (!types.Any(t => t!["category"]!.GetValue<string>() == "Color") ||
                    types.Any(t => t!.AsObject().Count != 3 || t["type_id"] == null || t["name"] == null))
                    throw new Exception("Assistant node catalog");
                var overview = System.Text.Json.Nodes.JsonNode.Parse(messages[2]!["content"]!.GetValue<string>())!;
                var media = System.Text.Json.Nodes.JsonNode.Parse(messages[3]!["content"]!.GetValue<string>())!;
                var project = System.Text.Json.Nodes.JsonNode.Parse(messages[5]!["content"]!.GetValue<string>())!;
                var path = media["footages"]![0]!["path"]!.GetValue<string>();
                if (!project["modified"]!.GetValue<bool>() || project["footages"] != null || project["path"] != null || overview["sequences"]![0]!["length"]!["num"]!.GetValue<int>() != 1)
                    throw new Exception("Project overview");
                if (!path.EndsWith("tone.mkv") || overview.ToJsonString().Contains(path) ||
                    overview["sequences"]![0]!["tracks"]![0]!["clips"]!.AsArray().Count != 1)
                    throw new Exception("Assistant context");
                return new HttpResponseMessage { Content = new StringContent("""
                    data: {"choices":[{"delta":{"reasoning_content":"检查轨道"}}]}

                    data: {"choices":[{"delta":{"content":"测试"}}]}

                    data: {"choices":[{"delta":{"content":"回复"}}]}

                    data: [DONE]


                    """, System.Text.Encoding.UTF8, "text/event-stream") };
            }
            if (Count > 3)
            {
                var names = ToolNames(json, out bool requestAccess);
                if (!requestAccess) throw new Exception("Missing request_access");
                if (HoldNoTools)
                {
                    if (names.Contains("media_list")) throw new Exception("Queued request inherited a later grant");
                    await Task.Delay(Timeout.Infinite, cancel);
                }
                if (names.Length != 7) throw new Exception("Edit tools");
                if (Count % 2 == 0)
                {
                    var call = Mark
                        ? """{"name":"marker_add","arguments":"{\"time\":0.5,\"name\":\"Review\"}"}"""
                        : Cut is ulong id
                        ? """{"name":"clip_split","arguments":"{\"clip\":\"ID\",\"time\":0.5}"}""".Replace("ID", id.ToString())
                        : """{"name":"track_add","arguments":"{\"kind\":\"audio\"}"}""";
                    return new HttpResponseMessage { Content = new StringContent(
                        """{"choices":[{"message":{"tool_calls":[{"id":"e","type":"function","function":CALL}]}}]}""".Replace("CALL", call)) };
                }
                var reply = json["messages"]!.AsArray().Last()!["content"]!.GetValue<string>();
                if (!System.Text.Json.Nodes.JsonNode.Parse(reply)!["proposed"]!.GetValue<bool>())
                    throw new Exception("Premature application");
                return new HttpResponseMessage { Content = new StringContent("""{"choices":[{"message":{"content":"建议"}}]}""") };
            }
            var ungranted = ToolNames(json, out bool access);
            if (!access) throw new Exception("Missing request_access");
            RequireNoEnvironmentMetadata(json);
            if (ungranted.Length != 0) throw new Exception("Leaked grants");
            await Task.Delay(Timeout.Infinite, cancel);
            throw new Exception();
        }
    }

    private sealed class AccessFixture : HttpMessageHandler
    {
        /// <summary>Permit reuse across successive test clients.</summary>
        protected override void Dispose(bool disposing) { }
        internal int Count;
        /// <summary>Collect function names from a model request.</summary>
        private static string[] ToolNames(System.Text.Json.Nodes.JsonNode json) =>
            json["tools"]?.AsArray().Select(t => t!["function"]!["name"]!.GetValue<string>()).ToArray() ?? [];
        /// <summary>Drive the assistant with fixture responses instead of a live provider.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!;
            Count++;
            RequireNoEnvironmentMetadata(json);
            var tools = ToolNames(json);
            if (Count == 1)
            {
                if (!tools.SequenceEqual(["request_access"])) throw new Exception("Normal chat leaked tools before frame access");
                return new HttpResponseMessage { Content = new StringContent("""
                    {"choices":[{"message":{"tool_calls":[{"id":"frames-request","type":"function","function":{"name":"request_access","arguments":"{\"access\":\"frames\"}"}}]}}]}
                    """) };
            }
            if (!tools.SequenceEqual(["preview_frame", "request_access"]))
                throw new Exception("Frame access did not resume with read-only preview tools");
            var messages = json["messages"]!.AsArray();
            if (Count == 2)
            {
                string? prompt = messages.Single(m => m?["role"]?.GetValue<string>() == "user")?["content"]?.GetValue<string>();
                if (prompt?.Contains("[Oak UI permission update:", StringComparison.Ordinal) != true ||
                    !prompt.Contains("arbitrary frames", StringComparison.Ordinal))
                    throw new Exception("Frame grant missing from same-turn resume");
                return new HttpResponseMessage { Content = new StringContent("""
                    {"choices":[{"message":{"tool_calls":[{"id":"access-preview","type":"function","function":{"name":"preview_frame","arguments":"{\"time\":0}"}}]}}]}
                    """) };
            }
            if (Count == 3)
            {
                var receipt = messages.SingleOrDefault(m => m?["tool_call_id"]?.GetValue<string>() == "access-preview");
                var preview = receipt?["content"]?.GetValue<string>() is string result
                    ? System.Text.Json.Nodes.JsonNode.Parse(result) : null;
                var images = messages.LastOrDefault(m => m?["role"]?.GetValue<string>() == "user")?["content"]
                    as System.Text.Json.Nodes.JsonArray;
                if (preview?["frame"]?.GetValue<int>() != 0 || images?.Any(p =>
                    p?["image_url"]?["url"]?.GetValue<string>().StartsWith("data:image/png;base64,", StringComparison.Ordinal) == true) != true)
                    throw new Exception("Preview frame was not returned to the resumed chat");
                return new HttpResponseMessage { Content = new StringContent("""{"choices":[{"message":{"content":"Frame access ok"}}]}""") };
            }
            throw new Exception("Unexpected frame access round");
        }
    }

    /// <summary>Check reasoning panel layout under long responses.</summary>
    private async Task VerifyReasoningLayout()
    {
        var view = new ReasoningView();
        conversation.Children.Add(view.Panel);
        UpdateAssistantEmptyState();
        try
        {
            string first = new('字', ReasoningView.PageSize - 1);
            string chunk = "🎬" + first;
            await Task.Run(() =>
            {
                view.Append(first);
                for (int i = 0; i < 512; i++) view.Append(chunk);
            });
            view.Refresh();
            if (!string.IsNullOrEmpty(view.Body.Text)) throw new Exception("Collapsed reasoning was laid out");
            view.Panel.IsExpanded = true;
            UpdateLayout();
            if (view.Body.Text is not { Length: > 0 and <= ReasoningView.PageSize + 1 })
                throw new Exception("Unbounded reasoning layout");
            view.Navigate(0);
            if (view.Body.Text != first) throw new Exception("Split surrogate at page end");
            view.Navigate(1);
            if (view.Body.Text != chunk) throw new Exception("Lost surrogate at page start");
            for (int i = 0; i < 5000; i++) view.Append("流");
            view.Refresh();
            if (view.Body.Text != chunk || view.Refresh()) throw new Exception("Reading position lost");
            view.Navigate(int.MaxValue);
            view.Append("完成");
            view.Finish();
            if (view.Body.Text?.EndsWith("完成") != true ||
                view.Snapshot()?.Length != first.Length + 512 * chunk.Length + 5002)
                throw new Exception("Final reasoning delta lost");
            var restored = new ReasoningView(view.Snapshot());
            restored.Panel.IsExpanded = true;
            if (restored.Body.Text != first) throw new Exception("Reasoning history");
            Console.WriteLine("REASONING_LAYOUT_OK");
        }
        finally
        {
            conversation.Children.Remove(view.Panel);
            UpdateAssistantEmptyState();
        }
    }

    /// <summary>Exercise conversation, tool permissions and editing through the panel.</summary>
    private async Task VerifyStartupSetup()
    {
        var before = preferences;
        var pending = StartupSetup();
        OwnedWindows.OfType<Oak.Views.StartupSetupView>().Single().Close();
        await pending;
        if (preferences != before || !preferences.NeedsSetup) throw new Exception("Closing saved setup");

        foreach (bool openAi in new[] { false, true })
        {
            pending = StartupSetup();
            await Task.Delay(80);
            var dialog = OwnedWindows.OfType<Oak.Views.StartupSetupView>().Single();
            dialog.UpdateLayout();
            T Field<T>(string tag) where T : Control =>
                dialog.GetVisualDescendants().OfType<T>().Single(c => Equals(c.Tag, tag));
            var resolution = Field<ComboBox>("preview-resolution");
            if (resolution.SelectedIndex != 1) throw new Exception("Preview default");
            resolution.SelectedIndex = 2;
            Field<CheckBox>("setup-proxy").IsChecked = false;
            Field<CheckBox>("setup-generate").IsChecked = true;
            Field<Button>(openAi ? "setup-configure-ai" : "setup-finish-preview")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (openAi)
            {
                await Task.Delay(100);
                OwnedWindows.OfType<Oak.Views.AssistantSetupView>().Single().Close();
            }
            await pending.WaitAsync(TimeSpan.FromSeconds(2));
            if (preferences.PreviewDivisor != 4 || preferences.UseProxyMedia || !preferences.AutoProxy || preferences.NeedsSetup)
                throw new Exception("Setup choices lost");
            await StartupSetup().WaitAsync(TimeSpan.FromSeconds(1));
            ApplyPreviewDefaults(before);
        }
        Console.WriteLine("STARTUP_SETUP_OK");
    }

    internal async Task VerifyAssistant()
    {
        await VerifyStartupSetup();
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        var fixture = new ChatFixture();
        assistantSetting = k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture";
        assistantTransport = () => fixture;
        Begin(EditorSession.Create());
        width.Text = "640";
        height.Text = "360";
        Create();
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!);
        right.Select(3);
        RefreshAssistantConfiguration();
        await VerifyReasoningLayout();
        var aiDraft = AiPreferences();
        var fields = ((StackPanel)aiDraft.Tab.Content!).Children.OfType<StackPanel>().SelectMany(panel => panel.Children)
            .OfType<TextBox>().ToArray();
        var url = fields.Single(c => Equals(c.Tag, "ai-base-url"));
        var key = fields.Single(c => Equals(c.Tag, "ai-api-key"));
        await Task.Yield();
        if (!string.IsNullOrEmpty(key.Text) || !aiDraft.Draft().ApiKeyFromEnvironment ||
            aiDraft.Draft().ApiKey != "fixture") throw new Exception("AI environment credential");
        key.Text = "explicit";
        if (aiDraft.Draft().ApiKey != "explicit") throw new Exception("AI key edit");
        url.Text = "https://other.invalid/v1";
        if (aiDraft.Draft().ApiKey != "") throw new Exception("AI credential crossed services");
        shareProject.IsChecked = autoEdit.IsChecked = true;
        aiDraft.Save(aiDraft.Draft());
        if (shareProject.IsChecked == true || autoEdit.IsChecked == true)
            throw new Exception("AI permissions crossed services");
        assistantSessionSettings = null;
        RefreshAssistantConfiguration();
        aiDraft.Cancel();
        bool originalLight = preferences.Light;
        SetLightTheme(true);
        if (assistantPanelBrush.Color.R < 200 || assistantTextBrush.Color.R > 100 ||
            assistantBubbleBrush.Color.R < 200 || assistantComposerBrush.Color.R < 200)
            throw new Exception("Assistant light theme contrast");
        SetLightTheme(false);
        if (assistantPanelBrush.Color.R > 100 || assistantTextBrush.Color.R < 200)
            throw new Exception("Assistant dark theme contrast");
        SetLightTheme(originalLight);
        Preferences(false, aiTab: true);
        await Task.Delay(60);
        var options = OwnedWindows.Single();
        options.UpdateLayout();
        var aiTabs = options.GetVisualDescendants().OfType<TabControl>()
            .Single(c => Equals(c.Tag, "ai-assistant-tabs"));
        if (aiTabs.Items.Count != 4) throw new Exception("AI assistant preference subpages");
        aiTabs.SelectedIndex = 1;
        options.UpdateLayout();
        if (!options.GetVisualDescendants().OfType<ComboBox>().Any(c => Equals(c.Tag, "speech-weights")))
            throw new Exception("Speech recognition preference subpage");
        aiTabs.SelectedIndex = 2;
        options.UpdateLayout();
        // Locate a media generation setting.
        T GenerationField<T>(string name) where T : Control => options.GetVisualDescendants()
            .OfType<T>().Single(c => Equals(c.Tag, "generation-image-" + name));
        GenerationField<CheckBox>("enabled").IsChecked = true;
        GenerationField<TextBox>("api-key").Text = "dummy";
        GenerationField<ComboBox>("provider").SelectedItem = "comfyui";
        if (GenerationField<TextBox>("api-key").Text != "" ||
            GenerationField<TextBox>("base-url").Text != "http://127.0.0.1:8188")
            throw new Exception("Generation credentials crossed services");
        GenerationField<ComboBox>("provider").SelectedItem = "runway";
        if (GenerationField<TextBox>("model").Text != "gen4_image")
            throw new Exception("Missing Runway image preset");
        GenerationField<ComboBox>("provider").SelectedItem = "custom";
        if (GenerationField<TextBox>("base-url").Text != "" ||
            GenerationField<TextBox>("template").Text != GenerationAdapter.Example(false))
            throw new Exception("Custom adapter must start with an example and its own address");
        aiTabs.SelectedIndex = 3;
        options.UpdateLayout();
        if (!options.GetVisualDescendants().OfType<CheckBox>().Any(c => Equals(c.Tag, "generation-video-enabled")))
            throw new Exception("Video generation preference subpage");
        options.Close();
        ShowAssistantSetup();
        await Task.Delay(40);
        var setup = OwnedWindows.Single(w => Equals(w.Tag, "assistant-setup"));
        // Resolve an onboarding control.
        T SetupControl<T>(string tag) where T : Control
        {
            setup.UpdateLayout();
            return setup.GetVisualDescendants().OfType<T>().SingleOrDefault(c => Equals(c.Tag, tag))
                ?? throw new Exception("Missing setup control " + tag);
        }
        SetupControl<Button>("setup-skip-ai").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(40);
        var generationTabs = SetupControl<TabControl>("setup-generation-tabs");
        if (generationTabs.Items.Count != 2 || SetupControl<CheckBox>("generation-image-enabled").IsChecked == true ||
            SetupControl<ComboBox>("generation-image-provider").SelectedItem as string != "openai")
            throw new Exception("Image generation setup controls");
        generationTabs.SelectedIndex = 1;
        await Task.Delay(40);
        if (SetupControl<CheckBox>("generation-video-enabled").IsChecked == true ||
            SetupControl<ComboBox>("generation-video-provider").SelectedItem as string != "openai")
            throw new Exception("Video generation setup controls");
        SetupControl<Button>("setup-skip-generation").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(40);
        SetupControl<ComboBox>("speech-weights").SelectedIndex = 1;
        SetupControl<Expander>("speech-manual").IsExpanded = true;
        await Task.Delay(80);
        if (SetupControl<TextBox>("speech-url").Text != SpeechDownload.Turbo.Url ||
            SetupControl<TextBox>("speech-path").Text != SpeechDownload.Turbo.Destination(OakPaths.Current))
            throw new Exception("Whisper setup destination");
        SetupControl<Button>("setup-finish").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (setup.IsVisible) throw new Exception("Assistant setup did not close");
        // Activate an assistant action.
        void Click() => sendQuestion.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        fixture.EmptyRound = 1;
        question.Text = "Empty timeline";
        shareFrame.IsChecked = shareShots.IsChecked = true;
        shareProject.IsChecked = shareMedia.IsChecked = shareNodes.IsChecked = true;
        autoEdit.IsChecked = true;
        Click();
        for (int i = 0; i < 160 && assistantCancel != null; i++) await Task.Delay(25);
        string emptyNotice = Local("序列为空，已跳过序列图片。", "Empty sequence; sequence images skipped.");
        bool noticeShown = conversation.Children.OfType<Border>().Any(b => b.Child is StackPanel card &&
            card.Children.OfType<SelectableTextBlock>().Any(t => t.Text == emptyNotice));
        if (answer.Text != "Empty timeline ok" || fixture.EmptyRound != 3 || !noticeShown ||
            document.Sources.Count != 1 || document.Length(ActiveSequence.Id).Numerator != 0 || assistantFailure != null)
            throw new Exception($"Empty sequence assistant {answer.Text} round={fixture.EmptyRound} notice={noticeShown}");
        Console.WriteLine("ASSISTANT_EMPTY_SEQUENCE_OK");
        if (autoEdit.IsChecked != true) throw new Exception("Autonomous grant reset after send");
        autoEdit.IsChecked = false;
        ClearAssistantChat();
        fixture.EmptyRound = 0;
        fixture.Count = 0;
        AppendMedia(document.Sources.Single());
        fixture.ProjectName = document.ProjectName;
        fixture.TrackKinds = document.Tracks(ActiveSequence.Id)
            .Select(t => t.Media.ToString().ToLowerInvariant()).ToArray();
        fixture.FootagePath = document.Sources.Single().Path;
        Click();
        if (fixture.Count != 0) throw new Exception("Empty prompt");
        question.Text = "剪辑";
        shareFrame.IsChecked = shareShots.IsChecked = true;
        shareProject.IsChecked = shareMedia.IsChecked = shareNodes.IsChecked = true;
        Click();
        var inFlight=assistantCancel ?? throw new Exception("Assistant did not start");
        SelectPage("effects");
        UpdateLayout();
        if (!assistantView.GetVisualAncestors().Contains(effectsPanels[2]) || !assistantView.IsEffectivelyVisible || assistantCancel!=inFlight)
            throw new Exception("Assistant lost active request");
        for (int i = 0; i < 100 && assistantCancel != null; i++) await Task.Delay(25);
        question.Text="继续";
        SelectPage("edit");
        UpdateLayout();
        if (!assistantView.GetVisualAncestors().Contains(right) || !assistantView.IsEffectivelyVisible || question.Text!="继续")
            throw new Exception("Assistant draft lost");
        question.Text="";
        foreach (bool fromEffects in new[] { false, true })
        {
            var detached=right.FloatPanel(3);
            int hidden=0;
            detached.PropertyChanged += (_,change) =>
            {
                if (change.Property==Visual.IsVisibleProperty && !detached.IsVisible) hidden++;
            };
            SelectPage(fromEffects ? "edit" : "effects");
            UpdateLayout();
            if (hidden!=0 || !detached.IsVisible || TopLevel.GetTopLevel(assistantView)!=detached)
                throw new Exception("Assistant window replaced or hidden");
            detached.Close();
            UpdateLayout();
            if (!assistantView.GetVisualAncestors().Contains(fromEffects ? right : effectsPanels[2]) ||
                !assistantView.IsEffectivelyVisible) throw new Exception("Assistant dock destination");
        }
        Console.WriteLine("ASSISTANT_WORKSPACE_OK");
        if (answer.Text != "测试回复" || shareProject.IsChecked != true || shareMedia.IsChecked != true || shareNodes.IsChecked != true)
            throw new Exception($"Assistant result {answer.Text}");
        if (shareFrame.IsChecked != true || shareShots.IsChecked != true) throw new Exception("Lost frame grants");
        var typed = new SelectableTextBlock();
        var pending = new TaskCompletionSource<string>();
        var typing = TypeAnswer(append => { append("第一段"); return pending.Task; }, typed, () => true, default);
        if (typed.Text != "第") throw new Exception("Typewriter did not begin before completion");
        pending.SetResult("第一段和结尾");
        if (await typing != "第一段和结尾" || typed.Text != "第一段和结尾") throw new Exception("Incomplete typewriter output");
        Console.WriteLine("ASSISTANT_VISION_STREAM_OK");
        var saved = ChatStore(ChatScope()).List().Single(t => t.Id == activeChat?.Id);
        if (!saved.Turns.Single().Tools.SequenceEqual(new[] { "timeline_get", "media_list", "effect_types", "project_info" }) ||
            saved.Turns.Length != 1 || saved.Turns[0].Reasoning != "检查轨道" || saved.Turns[0].Grants != (int)Grants)
            throw new Exception("Tool log or history permissions");
        ClearAssistantChat();
        ResumeLastChat();
        for (int i = 0; i < 100 && activeChat == null; i++) await Task.Delay(20);
        if (answer.Text != "测试回复" || activeChat?.Id != saved.Id)
            throw new Exception("Chat restore");
        ShowChatHistory();
        var historyWindow = OwnedWindows.OfType<Oak.Views.AssistantSessionsView>().Single();
        historyWindow.HistorySearch.Text = "测试回复";
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (historyWindow.Scroller.Content is not StackPanel results || !results.Children.OfType<DockPanel>().Any())
            throw new Exception("Missing reply in chat search");
        historyWindow.HistorySearch.Text = "not-found-42-zz";
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (results.Children.OfType<DockPanel>().Any()) throw new Exception("Ignored chat filter");
        historyWindow.Close();
        Console.WriteLine("ASSISTANT_HISTORY_OK");
        if (conversation.Children.Count != 2 || !string.IsNullOrEmpty(question.Text))
            throw new Exception("Chat transcript or composer did not update");
        shareFrame.IsChecked = shareShots.IsChecked = false;
        shareProject.IsChecked = shareMedia.IsChecked = shareNodes.IsChecked = false;
        // Busy sends queue instead of cancelling; Stop cancels the live run,
        // and all queued lines are sent together, once, in submission order.
        fixture.HoldNoTools = true;
        question.Text = "剪辑";
        Click();
        // Reopening a chat loads its saved evidence off the dispatcher before sending.
        for (int i = 0; i < 100 && fixture.Count < 3 && assistantCancel != null; i++) await Task.Delay(20);
        if (fixture.Count != 3 || assistantCancel == null) throw new Exception("Missing request");
        if (!assistantStrip.IsVisible || assistantStrip.Text != Labels.AiBusy)
            throw new Exception($"Missing busy strip {assistantStrip.Text}");
        if (!stopRun.IsVisible ||
            AutomationProperties.GetName(stopRun) != Labels.AiStop)
            throw new Exception($"Busy empty button {sendQuestion.Content}");
        SendKey(question, Key.Enter, KeyModifiers.None);
        if (assistantCancel == null || fixture.Count != 3)
            throw new Exception("Empty Enter stopped the busy run");
        question.Text = "draft";
        if (!stopRun.IsVisible || sendQuestion.Content as string != Labels.Ask ||
            AutomationProperties.GetName(sendQuestion) != Labels.Ask)
            throw new Exception($"Draft button {sendQuestion.Content}");
        question.Text = "";
        if (!stopRun.IsVisible)
            throw new Exception($"Cleared draft button {sendQuestion.Content}");
        question.Text = "draft";
        Click();
        if (question.Text != "" ||
            assistantStrip.Text != Labels.AiQueued || conversation.Children.Count != 5 ||
            !stopRun.IsVisible)
            throw new Exception($"Queue assistant {assistantStrip.Text} {conversation.Children.Count}");
        question.Text = "second-part";
        if (!stopRun.IsVisible || sendQuestion.Content as string != Labels.Ask)
            throw new Exception($"Second draft button {sendQuestion.Content}");
        Click();
        if (question.Text != "" ||
            assistantStrip.Text != Labels.AiQueued || conversation.Children.Count != 6 ||
            !stopRun.IsVisible)
            throw new Exception($"Queue second message {assistantStrip.Text} {conversation.Children.Count}");
        stopRun.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 100 && fixture.Count < 4; i++) await Task.Delay(25);
        if (!fixture.SentMessages.Contains(@"draft\n\nsecond-part") ||
            fixture.SentMessages.Split("second-part").Length != 2 || fixture.SentMessages.Split("draft").Length != 2)
            throw new Exception("Queued lines did not reach the model exactly once in order");
        if (fixture.Count != 4 || assistantCancel == null || conversation.Children.Count != 7 ||
            assistantStrip.Text != Labels.AiBusy || !stopRun.IsVisible)
            throw new Exception($"Queued run did not start after stop {fixture.Count} {conversation.Children.Count} {assistantStrip.Text}");
        stopRun.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 100 && assistantCancel != null; i++) await Task.Delay(25);
        if (assistantCancel != null || answer.Text != Labels.AiStopped || !question.IsEnabled ||
            sendQuestion.Content as string != Labels.Ask || assistantStrip.IsVisible)
            throw new Exception($"Stop assistant {answer.Text} {assistantStrip.Text}");
        if (activeChat == null || ChatStore(ChatScope()).List().Single(t => t.Id == activeChat.Id)
                .Turns.Last() is not { Prompt: "draft\n\nsecond-part", PromptParts: ["draft", "second-part"], Pending: not null })
            throw new Exception("Stopped queued turn missing from history");
        fixture.HoldNoTools = false;
        fixture.Count = 3;
        question.Text = "draft";
        ClearAssistantChat();
        if (conversation.Children.Count != 0 || question.Text != "draft" || suggestion.Children.Count != 0)
            throw new Exception("Clear transcript");
        var examples = ((StackPanel)assistantEmpty).Children.OfType<Button>().ToArray();
        if (examples.Length != 3) throw new Exception("Missing assistant examples");
        examples[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (question.Text != Labels.AiExample1) throw new Exception($"Example prompt {question.Text}");
        var seq = selected!.Value;
        // Read current audio lanes for edit assertions.
        int AudioTracks() => document.Tracks(seq.Id).Count(t => t.Media == TrackMedia.Audio);
        // Resolve the video fixture for assistant checks.
        TimelineTrack Video() => document.Tracks(seq.Id).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        // Request a suggestion and capture the initial edit revision.
        async Task Suggest()
        {
            long before = EditHistory.Position;
            shareProject.IsChecked = allowEdit.IsChecked = true;
            question.Text = "剪辑";
            Click();
            for (int i = 0; i < 100 && assistantCancel != null; i++) await Task.Delay(25);
            if (suggestion.Children.Count != 3 || allowEdit.IsChecked != true || EditHistory.Position != before)
                throw new Exception($"Missing or premature edit {answer.Text}");
        }
        // Respond to an outstanding approval request.
        void Decide(int index) => ((Button)suggestion.Children[index]).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        int count = AudioTracks();
        long position = EditHistory.Position;
        await Suggest();
        await VerifyPendingSuggestionQueue(fixture);
        if (AudioTracks() != count || suggestion.Children.Count != 0) throw new Exception("Dismiss");
        await Suggest();
        Decide(1);
        if (AudioTracks() != count + 1 || EditHistory.Position != position + 1) throw new Exception("Append");
        Change(document.Undo);
        if (AudioTracks() != count) throw new Exception("Undo append");
        await Suggest();
        AddTrack(TrackMedia.Video);
        Decide(1);
        if (status.Text != Labels.AiStale || AudioTracks() != count) throw new Exception("Stale edit");
        Change(document.Undo);
        title.Text = "Other sequence";
        Create();
        var other = selected!.Value;
        Fill(seq);
        await Suggest();
        Fill(other);
        Fill(seq);
        Decide(1);
        if (status.Text != Labels.AiStale || AudioTracks() != count) throw new Exception("Revisited sequence");
        position = EditHistory.Position;
        fixture.Cut = Video().Blocks.Single().Id;
        await Suggest();
        if (((TextBlock)suggestion.Children[0]).Text?.Contains($"#{fixture.Cut} · {Labels.AiCut}") != true)
            throw new Exception("Missing target in confirmation");
        Decide(1);
        if (Video().Blocks.Count != 2 || EditHistory.Position != position + 1) throw new Exception("Split");
        Change(document.Undo);
        if (Video().Blocks.Count != 1) throw new Exception("Undo split");
        fixture.Mark = true;
        await Suggest();
        if (((TextBlock)suggestion.Children[0]).Text?.Contains("15 · Review") != true ||
            document.Markers(seq.Id).Count != 0) throw new Exception("Marker preview");
        Decide(1);
        if (document.Markers(seq.Id).Single().Label != "Review") throw new Exception("Add marker");
        Change(document.Undo);
        if (document.Markers(seq.Id).Count != 0) throw new Exception("Undo marker");
        // Error strip keeps the category plus the concrete HTTP detail, and Retry re-sends the last line.
        fixture.FailNext = true;
        question.Text = "error test";
        Click();
        for (int i = 0; i < 100 && assistantCancel != null; i++) await Task.Delay(25);
        if (assistantFailure is not AssistantFailure failure || failure.Kind != AssistantFailureKind.Api ||
            assistantStrip.Text?.StartsWith(Labels.AiErrorApi) != true ||
            !assistantStrip.Text.Contains("HTTP 503") || !assistantStrip.IsVisible ||
            !retryAssistant.IsVisible || sendQuestion.Content as string != Labels.Ask)
            throw new Exception($"Assistant error strip {assistantStrip.Text}");
        if (activeChat == null || ChatStore(ChatScope()).List().Single(t => t.Id == activeChat.Id)
                .Turns.Last() is not { Prompt: "error test", Pending: not null })
            throw new Exception("HTTP failure missing from history");
        int failedBubbles = conversation.Children.Count;
        fixture.SimpleReply = true;
        retryAssistant.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 100 && assistantCancel != null; i++) await Task.Delay(25);
        if (answer.Text != "重试成功" || conversation.Children.Count != failedBubbles + 2 ||
            assistantFailure != null || assistantStrip.IsVisible || retryAssistant.IsVisible)
            throw new Exception($"Assistant retry {answer.Text} {assistantStrip.Text}");
        int original = AudioTracks();
        shareProject.IsChecked = shareNodes.IsChecked = shareMedia.IsChecked = false;
        autoEdit.IsChecked = true;
        if (shareProject.IsChecked == true || shareNodes.IsChecked == true || shareMedia.IsChecked == true ||
            autoEdit.IsChecked != true)
            throw new Exception("Autonomous grant depends on other grants");
        if (!shareSpeech.IsVisible || shareSpeech.IsChecked == true) throw new Exception("Speech requires opt-in");
        shareSpeech.IsChecked = true;
        fixture.AutoSource = document.Sources.First(s => s.Width > 0).Id;
        fixture.AutoRound = 1;
        question.Text = "Add two audio tracks";
        Click();
        for (int i = 0; i < 160 && assistantCancel != null; i++) await Task.Delay(25);
        if (answer.Text != "Done" || fixture.AutoRound != 7 || autoEdit.IsChecked != true || shareSpeech.IsChecked != true ||
            AudioTracks() != original + 2 || suggestion.Children.Count != 0)
            throw new Exception($"Autonomous edits {answer.Text} {fixture.AutoRound} {AudioTracks()}");
        Change(document.Undo);
        Change(document.Undo);
        if (AudioTracks() != original) throw new Exception("Autonomous undo");
        Console.WriteLine("AUTONOMOUS_UI_OK");
        ClearAssistantChat();
        autoEdit.IsChecked = false;
        shareProject.IsChecked = shareMedia.IsChecked = shareNodes.IsChecked = allowEdit.IsChecked = false;
        shareFrame.IsChecked = shareAnyFrame.IsChecked = shareShots.IsChecked = shareSpeech.IsChecked = false;
        var accessFixture = new AccessFixture();
        assistantTransport = () => accessFixture;
        long accessPosition = EditHistory.Position, accessRevision = document.Revision;
        question.Text = "Inspect one frame";
        Click();
        for (int i = 0; i < 100 && !OwnedWindows.Any(w => Equals(w.Tag, "assistant-access")); i++)
            await Task.Delay(25);
        var accessDialog = OwnedWindows.SingleOrDefault(w => Equals(w.Tag, "assistant-access"))
            ?? throw new Exception($"Missing frame access prompt {answer.Text}");
        accessDialog.UpdateLayout();
        accessDialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "access-always"))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 160 && assistantCancel != null; i++) await Task.Delay(25);
        if (answer.Text != "Frame access ok" || accessFixture.Count != 3 || assistantFailure != null ||
            shareAnyFrame.IsChecked != true || Grants != AssistantGrants.AnyFrame || conversation.Children.Count != 2 ||
            EditHistory.Position != accessPosition || document.Revision != accessRevision || suggestion.Children.Count != 0)
            throw new Exception($"Frame access resume {answer.Text} rounds={accessFixture.Count} grants={Grants}");
        Console.WriteLine("ASSISTANT_FRAME_ACCESS_OK");
        // Scroll follow regression: queued auto-scroll must leave a manually scrolled-up transcript alone,
        // then resume once the transcript returns to the bottom and grows.
        ClearAssistantChat();
        right.Select(3);
        UpdateLayout();
        if (right.SelectedIndex != 3 || assistantPanel == null ||
            !conversationScroll.GetVisualAncestors().Contains(assistantPanel))
            throw new Exception("Assistant scroll panel is not selected");
        // Append a conversation row to exercise scroll behavior.
        void AddScrollRow() => conversation.Children.Add(
            new Border { Height = 120, Child = new TextBlock { Text = "scroll fixture" } });
        for (int i = 0; i < 8; i++) AddScrollRow();
        UpdateAssistantEmptyState();
        // Measure the furthest possible chat scroll offset.
        double MaxAssistantScroll() =>
            Math.Max(0, conversationScroll.Extent.Height - conversationScroll.Viewport.Height);
        // Wait for the layout pass that updates chat position.
        async Task WaitAssistantScroll(Func<bool> ready, string label)
        {
            for (int i = 0; i < 100; i++)
            {
                UpdateLayout();
                if (ready()) return;
                await Task.Delay(20);
            }
            UpdateLayout();
            if (!ready())
                throw new Exception($"Assistant scroll {label}: offset={conversationScroll.Offset} extent={conversationScroll.Extent} viewport={conversationScroll.Viewport}");
        }
        await WaitAssistantScroll(() => conversationScroll.IsEffectivelyVisible &&
            conversationScroll.Viewport.Height > 0 &&
            conversationScroll.Extent.Height > conversationScroll.Viewport.Height + 200, "overflow layout");
        double foldedHeight = conversationScroll.Viewport.Height;
        contextToggle.IsChecked = true;
        await WaitAssistantScroll(() => contextOptions.IsEffectivelyVisible &&
            conversationScroll.Viewport.Height > 0 && conversationScroll.Viewport.Height <= foldedHeight, "context expansion");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        UpdateLayout();
        var aiPanel = assistantPanel ?? throw new Exception("Missing assistant panel");
        var optionsScroll = contextOptions.GetVisualAncestors()
            .TakeWhile(v => !ReferenceEquals(v, aiPanel)).OfType<ScrollViewer>().FirstOrDefault()
            ?? throw new Exception("Missing assistant context scroll");
        if (autoEdit.GetVisualAncestors().TakeWhile(v => !ReferenceEquals(v, aiPanel)).OfType<ScrollViewer>().Any() ||
            optionsScroll.Offset.Y > 0.5 ||
            shareFrame.Bounds.Height <= 0 || optionsScroll.Viewport.Height < shareFrame.Bounds.Height - 1)
            throw new Exception($"Assistant context scroll: offset={optionsScroll.Offset} viewport={optionsScroll.Viewport} frame={shareFrame.Bounds}");
        var autoOrigin = autoEdit.TranslatePoint(default, aiPanel);
        var composerOrigin = question.TranslatePoint(default, aiPanel);
        if (autoOrigin == null || autoOrigin.Value.Y < -0.5 ||
            composerOrigin == null || composerOrigin.Value.Y + question.Bounds.Height > aiPanel.Bounds.Height + 0.5)
            throw new Exception($"Assistant context bounds: auto={autoOrigin} composer={composerOrigin} panel={aiPanel.Bounds}");
        contextToggle.IsChecked = false;
        await WaitAssistantScroll(() => !contextOptions.IsEffectivelyVisible &&
            conversationScroll.Viewport.Height >= foldedHeight - 1, "context collapse");
        Console.WriteLine("ASSISTANT_LAYOUT_OK");
        ScrollAssistantToEnd();
        await WaitAssistantScroll(() => conversationScroll.Offset.Y >= MaxAssistantScroll() - 1, "initial scroll");
        double raised = MaxAssistantScroll() / 2;
        ScrollAssistantToEnd(); // Already queued when the user scrolls up.
        conversationScroll.Offset = new Vector(conversationScroll.Offset.X, raised);
        await WaitAssistantScroll(() => Math.Abs(conversationScroll.Offset.Y - raised) <= 1, "manual scroll up");
        AddScrollRow();
        UpdateAssistantEmptyState();
        UpdateLayout();
        double held = conversationScroll.Offset.Y;
        ScrollAssistantToEnd();
        await Task.Delay(80);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        UpdateLayout();
        if (Math.Abs(conversationScroll.Offset.Y - held) > 1 || conversationScroll.Offset.Y >= MaxAssistantScroll() - 1)
            throw new Exception($"Assistant scroll left user offset {held} → {conversationScroll.Offset.Y} (max {MaxAssistantScroll()})");
        double bottom = MaxAssistantScroll();
        conversationScroll.Offset = new Vector(conversationScroll.Offset.X, bottom);
        await WaitAssistantScroll(() => Math.Abs(conversationScroll.Offset.Y - bottom) <= 1, "return to bottom");
        double extentBefore = conversationScroll.Extent.Height;
        AddScrollRow();
        UpdateAssistantEmptyState();
        UpdateLayout();
        ScrollAssistantToEnd();
        await WaitAssistantScroll(() => conversationScroll.Extent.Height > extentBefore + 20 &&
            conversationScroll.Offset.Y >= MaxAssistantScroll() - 1, "auto follow resume");
        ClearAssistantChat();
        UpdateLayout();
        if (conversation.Children.Count != 0 || conversationScroll.IsVisible || !assistantEmpty.IsVisible)
            throw new Exception("Assistant scroll cleanup");
        contextToggle.IsChecked = true;
        await WaitAssistantScroll(() => contextOptions.IsEffectivelyVisible &&
            assistantEmptyScroll.Viewport.Height > 0 &&
            optionsScroll.Viewport.Height >= shareFrame.Bounds.Height - 1, "empty context expansion");
        if (autoEdit.TranslatePoint(default, aiPanel) is not { Y: >= -0.5 } ||
            question.TranslatePoint(default, aiPanel) is not { } emptyComposer ||
            emptyComposer.Y + question.Bounds.Height > aiPanel.Bounds.Height + 0.5)
            throw new Exception($"Assistant empty context bounds: panel={aiPanel.Bounds}");
        contextToggle.IsChecked = false;
        await WaitAssistantScroll(() => !contextOptions.IsEffectivelyVisible, "empty context collapse");
        Console.WriteLine("ASSISTANT_SCROLL_OK");
        // YOLO warns before arming, auto-confirms once access without persisting it,
        // and auto-applies edit suggestions as undoable changes.
        if (assistantYolo.IsChecked == true || YoloEnabled) throw new Exception("YOLO enabled by default");
        // Locate the confirmation for automatic approval.
        async Task<Window> YoloWarning()
        {
            for (int i = 0; i < 100; i++)
            {
                UpdateLayout();
                if (OwnedWindows.SingleOrDefault(w => Equals(w.Tag, "assistant-yolo-warning")) is { } warning)
                {
                    warning.UpdateLayout();
                    return warning;
                }
                await Task.Delay(20);
            }
            throw new Exception("Missing YOLO warning");
        }
        // Change the automatic approval checkbox.
        void PressYolo(Window warning, string tag) => warning.GetVisualDescendants().OfType<Button>()
            .Single(b => Equals(b.Tag, tag)).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        // Wait for the warning interaction to settle.
        async Task WaitYolo(bool enabled, string label)
        {
            for (int i = 0; i < 100; i++)
            {
                UpdateLayout();
                if (!OwnedWindows.Any(w => Equals(w.Tag, "assistant-yolo-warning")) &&
                    (assistantYolo.IsChecked == true) == enabled && YoloEnabled == enabled) return;
                await Task.Delay(20);
            }
            throw new Exception($"YOLO {label} state={assistantYolo.IsChecked}/{YoloEnabled}");
        }
        assistantYolo.IsChecked = true;
        var yoloWarning = await YoloWarning();
        if (yoloWarning.Title?.Contains("You Only Live Once!", StringComparison.Ordinal) != true &&
            !yoloWarning.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text?.Contains("You Only Live Once!", StringComparison.Ordinal) == true))
            throw new Exception("YOLO warning text");
        PressYolo(yoloWarning, "yolo-cancel");
        await WaitYolo(false, "cancel");
        assistantYolo.IsChecked = true;
        (await YoloWarning()).Close();
        await WaitYolo(false, "close");
        assistantYolo.IsChecked = true;
        PressYolo(await YoloWarning(), "yolo-enable");
        await WaitYolo(true, "enable");
        // Exercise only the approval boundary. Never submit a paid job from smoke tests.
        var profile = new GenerationProfile("openai", "https://example.invalid/v1", "fixture", "");
        var generation = new GenerationRequest(false, "fixture", 512, 512, 0, null);
        using var approvalTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        if (!await ApproveGeneration(profile, generation, generation, approvalTimeout.Token))
            throw new Exception("YOLO generation did not auto-confirm");
        var yoloGrants = Grants;
        var consent = ConfirmAssistantAccess(AssistantGrants.Media, default);
        if (await Task.WhenAny(consent, Task.Delay(500)) != consent)
        {
            foreach (var dialog in OwnedWindows.Where(w => Equals(w.Tag, "assistant-access")).ToArray()) dialog.Close();
            throw new Exception("YOLO access opened a dialog");
        }
        if (await consent != AssistantAccessChoice.Once || Grants != yoloGrants ||
            shareMedia.IsChecked == true || OwnedWindows.Any(w => Equals(w.Tag, "assistant-access")))
            throw new Exception("YOLO access choice or persisted grant");
        var yoloSeq = selected ?? throw new Exception("Missing YOLO sequence");
        int yoloAudio = document.Tracks(yoloSeq.Id).Count(t => t.Media == TrackMedia.Audio);
        ShowSuggestion(new EditProposal(yoloSeq, TrackMedia.Audio, yoloAudio, null, null, 0),
            document.Revision, selectionRevision);
        if (document.Tracks(yoloSeq.Id).Count(t => t.Media == TrackMedia.Audio) != yoloAudio + 1)
            throw new Exception("YOLO suggestion did not apply");
        Change(document.Undo);
        if (document.Tracks(yoloSeq.Id).Count(t => t.Media == TrackMedia.Audio) != yoloAudio)
            throw new Exception("YOLO suggestion undo");
        int yoloOwned = OwnedWindows.Count;
        assistantYolo.IsChecked = false;
        await Task.Delay(60);
        if (YoloEnabled || assistantYolo.IsChecked == true || OwnedWindows.Count != yoloOwned)
            throw new Exception("YOLO uncheck");
        using var declineGeneration = new CancellationTokenSource();
        var approval = ApproveGeneration(profile, generation, generation, declineGeneration.Token);
        if (approval.IsCompleted || OwnedWindows.Count <= yoloOwned)
            throw new Exception("Generation confirmation not restored");
        declineGeneration.Cancel();
        if (await approval) throw new Exception("Cancelled generation approved");
        Console.WriteLine("ASSISTANT_YOLO_OK");
        Console.WriteLine("ASSISTANT_OK");
        Close();
    }

    /// <summary>Exercise the editor extension protocol.</summary>
    internal async Task VerifyExtension()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        // Fill a real pipe whose reader is not consuming input. Stop while the write is pending.
        using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/sleep", "0.4")
            { UseShellExecute = false, RedirectStandardInput = true })!)
        {
            using var stop = new CancellationTokenSource();
            var write = child.StandardInput.BaseStream.WriteAsync(new byte[4 * 1024 * 1024], stop.Token);
            if (write.IsCompleted) throw new Exception("Expected backpressure");
            stop.Cancel();
            Reap(child);
            try { await write; throw new Exception("Unexpected write success"); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        }
        Begin(EditorSession.Create());
        width.Text = "640";
        height.Text = "360";
        Create();
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!);
        AppendMedia(document.Sources.Single());
        string manifest = ExtensionManifest ?? throw new Exception("Missing CLI option");
        string marker = Path.Combine(Path.GetDirectoryName(manifest)!, "queried");
        long before = EditHistory.Position;
        var seq = selected!.Value.Id;
        var initial = document.Tracks(seq);
        int decisions = 0;
        for (int i = 0; i < 200 && !File.Exists(marker) && reader != null; i++)
        {
            await Task.Delay(50);
            if (editPrompt is not { IsVisible: true } prompt) continue;
            var choice = decisions++ switch
            {
                0 => Labels.Deny, 1 => Labels.AiApply, 2 => Labels.SessionAllow,
                _ => throw new Exception("Unexpected confirmation")
            };
            prompt.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, choice))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        if (AllowEdits)
        {
            for (int i = 0; i < 100 && reader != null; i++) await Task.Delay(50);
            if (reader != null || extensionToken != null || picking || !shellBody.IsEnabled)
                throw new Exception("Extension crash left an open group");
            if (decisions != 3 || EditHistory.Position != before + 1 || document.Tracks(seq).Count != initial.Count + 1)
                throw new Exception($"Extension transaction {decisions} {status.Text}");
            Change(document.Undo);
            if (document.Tracks(seq).Count != initial.Count ||
                document.Tracks(seq).SelectMany(t => t.Blocks).Count(b => b.IsClip) != 2)
                throw new Exception("Extension undo");
            var floatingPanel = right.FloatPanel(1);
            var open = await DispatchExtension("""{"id":1,"method":"edit.begin","params":{"label":"Expiry"}}""");
            if (extensionToken == null || floatingPanel.IsEnabled) throw new Exception(open);
            floatingPanel.Close();
            string saved = extensionToken;
            string add = """{"id":3,"method":"timeline.add_track","params":{"txn":"TOKEN","sequence":"SEQ","type":"video"}}"""
                .Replace("TOKEN", saved).Replace("SEQ", seq.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string created = await DispatchExtension(add);
            if (document.Tracks(seq).Count != initial.Count + 1) throw new Exception(created);
            if (document.Tick()) throw new Exception("Autosave in open transaction");
            try { document.Undo(); throw new Exception("Undo escaped during transaction"); }
            catch (InvalidOperationException) { }
            extensionStarted -= 61 * System.Diagnostics.Stopwatch.Frequency;
            string expired = await DispatchExtension("""{"id":2,"method":"edit.commit","params":{"txn":"TOKEN"}}""".Replace("TOKEN", saved));
            if (!expired.Contains("-32001") || extensionToken != null || picking || EditHistory.Position != before ||
                document.Tracks(seq).Count != initial.Count)
                throw new Exception("Expired transaction committed");
            Console.WriteLine("EXTENSION_EDIT_OK");
        }
        if (!File.Exists(marker)) throw new Exception($"Extension query failed {status.Text}");
        Close();
        if (!AllowEdits && !File.Exists(marker + ".stopped")) throw new Exception("Missing shutdown");
        Console.WriteLine("EXTENSION_OK");
    }

    /// <summary>Verify timeline interchange from workspace commands.</summary>
    internal async Task VerifyExchange()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "导入.otio");
            using (var source = EditorSession.Create())
            {
                source.CreateSequence("剪辑", 640, 360, new(30, 1));
                source.Import(Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!);
                source.PlaceLinked(source.MediaItems().Single().Id, 5, 30);
                await source.ExportTimelineAsync(path);
            }
            chooseFile = _ => Task.FromResult<string?>(path);
            // Wait for interchange work to finish.
            async Task Wait()
            {
                for (int i = 0; i < 200 && picking; i++) await Task.Delay(40);
                if (picking || status.Text != $"{Labels.ExchangeNotice}   {path}")
                    throw new Exception($"Timeline transfer {status.Text}");
            }
            SendKey(this, Key.O);
            await Wait();
            if (document.Sequences.Single().Width != 640 || !document.Sources.Single().HasAudio)
                throw new Exception("Timeline open");
            var exportMenu = ((MenuItem)menu.Items[0]!).Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Local("导出", "Export")));
            var sequenceItem = exportMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Local("序列…", "Sequence…")));
            var timelineItem = exportMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Local("时间线…", "Timeline…")));
            if (sequenceItem == timelineItem || exportMenu.Items.Count != 3 ||
                !exportMenu.Items.Contains(exportSubtitleMenu))
                throw new Exception("Timeline export submenu");
            // Choose the requested format.
            void Choose(MenuItem item) => item.RaiseEvent(
                new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            // Open timeline export settings.
            async Task<Window> OpenTimelineDialog()
            {
                Choose(timelineItem);
                for (int i = 0; i < 100; i++)
                {
                    var found = OwnedWindows.FirstOrDefault(w =>
                        w.IsVisible && w.Title == Local("导出时间线", "Export timeline"));
                    if (found != null)
                    {
                        found.UpdateLayout();
                        return found;
                    }
                    await Task.Delay(20);
                }
                throw new Exception("Missing timeline export dialog");
            }
            // Resolve a dialog control by test tag.
            static T Tagged<T>(Control dialog, string tag) where T : Control =>
                dialog.GetVisualDescendants().OfType<T>().Single(control => Equals(control.Tag, tag));
            // Activate an interchange action.
            static void Press(Button button) => button.RaiseEvent(
                new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var requested = new List<Operation>();
            chooseFile = operation =>
            {
                requested.Add(operation);
                return Task.FromResult<string?>(null);
            };
            var dialog = await OpenTimelineDialog();
            var format = Tagged<ComboBox>(dialog, "timeline-format");
            if (format.SelectedIndex != 0 || format.ItemCount != 2 ||
                !dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.Text == Labels.ExchangeNotice))
                throw new Exception("Timeline export defaults");
            string? statusBefore = status.Text;
            Press(Tagged<Button>(dialog, "timeline-cancel"));
            if (dialog.IsVisible || requested.Count != 0 || picking || status.Text != statusBefore)
                throw new Exception("Timeline export cancel");
            foreach (var op in new[] { Operation.Otio, Operation.Fcpxml })
            {
                path = Path.Combine(dir.FullName, op == Operation.Otio ? "out.otio" : "out.fcpxml");
                requested.Clear();
                chooseFile = operation =>
                {
                    requested.Add(operation);
                    return Task.FromResult<string?>(path);
                };
                dialog = await OpenTimelineDialog();
                format = Tagged<ComboBox>(dialog, "timeline-format");
                if (format.SelectedIndex != 0) throw new Exception("Timeline format default");
                format.SelectedIndex = op == Operation.Otio ? 0 : 1;
                Press(Tagged<Button>(dialog, "timeline-confirm"));
                await Wait();
                if (new FileInfo(path).Length == 0) throw new Exception("Timeline save");
                if (!requested.SequenceEqual([op]))
                    throw new Exception($"Timeline operation {string.Join(',', requested)}");
            }
            foreach (var op in new[] { Operation.Otio, Operation.Fcpxml, Operation.Save })
            {
                path = Path.Combine(dir.FullName, op == Operation.Save ? "out.ove" :
                    op == Operation.Otio ? "out.otio" : "out.fcpxml");
                File.WriteAllText(path, "previous");
                foreach (bool replace in new[] { false, true })
                {
                    Pick(op);
                    for (int i = 0; i < 200 && !OwnedWindows.Any(w => Equals(w.Tag, "export-overwrite")); i++)
                        await Task.Delay(20);
                    var prompt = OwnedWindows.Single(w => Equals(w.Tag, "export-overwrite"));
                    prompt.UpdateLayout();
                    Press(Tagged<Button>(prompt, replace ? "export-overwrite-confirm" : "export-overwrite-cancel"));
                    for (int i = 0; i < 200 && picking; i++) await Task.Delay(40);
                    if (picking || (File.ReadAllText(path) == "previous") == replace)
                        throw new Exception($"Overwrite {op} {replace}: {status.Text}");
                }
                if (op == Operation.Save)
                {
                    document.Save();
                    using var reopened = EditorSession.RestoreOve(File.ReadAllBytes(path));
                    if (reopened.VideoSequences().Count != 1) throw new Exception("Invalid replacement project");
                }
                else
                {
                    using var reopened = await EditorSession.ImportTimelineAsync(path);
                }
            }
            path = Path.Combine(dir.FullName, "out.fcpxml");
            var current = document;
            var previous = selected?.Id;
            Choose(((MenuItem)menu.Items[0]!).Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Labels.ImportSequences)));
            await Wait();
            if (requested.Last() != Operation.ImportSequences || document != current ||
                selected?.Id != previous || document.Sequences.Count != 2 || document.Sources.Count != 2 ||
                (bins.SelectedItem as Folder)?.Id == null || previous is not ulong host)
                throw new Exception($"Import into project failed: {status.Text}");
            var imported = document.Sequences.Single(s => s.Id != host).Id;
            var lane = document.Tracks(host).First(t => t.Media == TrackMedia.Video);
            DropSequence(imported, lane, 30);
            var nested = document.Tracks(host).Single(t => t.Id == lane.Id).Blocks.Last();
            if (!OpenClip(nested.Id) || selected?.Id != imported)
                throw new Exception("Cannot edit the nested sequence");
            Console.WriteLine("EXCHANGE_UI_OK");
            Close();
        }
        finally { chooseFile = ChooseFile; dir.Delete(true); }
    }

    /// <summary>Exercise export settings, output and queue state.</summary>
    internal async Task VerifyExport()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        Begin(EditorSession.Create());
        SendKey(this, Key.M);
        if (status.Text != Labels.Select) throw new Exception("Export without sequence");
        var exportMenu = ((MenuItem)menu.Items[0]!).Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Local("导出", "Export")));
        var sequenceItem = exportMenu.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Local("序列…", "Sequence…")));
        var timelineItem = exportMenu.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Local("时间线…", "Timeline…")));
        if (exportMenu.Items.Count != 3 || !exportMenu.Items.Contains(exportSubtitleMenu) ||
            !Equals(exportSubtitleMenu.Header, Local("字幕…", "Subtitles…")) ||
            sequenceItem == timelineItem)
            throw new Exception("Export submenu");
        sequenceItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (status.Text != Labels.Select ||
            OwnedWindows.Any(w => w.IsVisible && w.Title == Local("导出序列", "Export sequence")))
            throw new Exception("Sequence export without selection");
        width.Text = "640";
        height.Text = "360";
        Create();
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_LINKED_MEDIA")!);
        AppendMedia(document.Sources.Single());
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string video = Path.Combine(folder.FullName, "测试.mp4");
            string audio = Path.Combine(folder.FullName, "测试.wav");
            string clean = Path.Combine(folder.FullName, "无字幕.mp4");
            string master = Path.Combine(folder.FullName, "母版.mov");
            ulong id = selected!.Value.Id;
            var empty = document.ReadCaptions(id);
            Change(() => document.ReplaceCaptions(id, empty, empty.AddTrack("Titles", "en").Insert(0, 0, 15, "Oak export")));
            var original = document.ReadCaptions(id).Tracks.Single();
            long position = EditHistory.Position;
            var requested = new List<Operation>();
            // Allocate an output path in the fixture directory.
            Task<string?> PathFor(Operation op) => Task.FromResult<string?>(op switch
            {
                Operation.Video => video,
                Operation.CleanVideo => clean,
                Operation.ProRes => master,
                Operation.Wave => audio,
                _ => throw new Exception("Unexpected export")
            });
            chooseFile = op =>
            {
                requested.Add(op);
                return PathFor(op);
            };
            // Wait for export progress.
            async Task Wait(bool start = false)
            {
                for (int i = 0; i < 300 && (picking || !start && exports.Count != 0); i++) await Task.Delay(40);
                if (picking || start != exportPanel.IsVisible) throw new Exception($"Export state {status.Text}");
            }
            // Poll for a completion condition without blocking the dispatcher.
            async Task Until(Func<bool> ready, string message)
            {
                for (int i = 0; i < 300 && !ready(); i++) await Task.Delay(20);
                if (!ready()) throw new Exception($"{message} {status.Text}");
            }
            // Trigger an export command.
            static void Press(Button button) => button.RaiseEvent(
                new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            // Find a tagged export control.
            static T Tagged<T>(Control dialog, string tag) where T : Control =>
                dialog.GetVisualDescendants().OfType<T>().Single(control => Equals(control.Tag, tag));
            // Open sequence export settings.
            async Task<Oak.Views.SequenceExportView> OpenSequenceDialog(bool fresh = true)
            {
                if (fresh)
                {
                    // Independent encoder fixtures start from defaults.
                    deliveryDrafts.Clear();
                    captureDelivery = null;
                }
                sequenceItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                for (int i = 0; i < 100; i++)
                {
                    var found = ExportSlot.Content as Oak.Views.SequenceExportView;
                    UpdateLayout();
                    if (!Delivery.IsVisible || !JobQueue.IsEffectivelyVisible) throw new Exception("Delivery workspace missing");
                    if (found != null)
                    {
                        found.UpdateLayout();
                        return found;
                    }
                    await Task.Delay(20);
                }
                throw new Exception("Missing sequence export dialog");
            }
            var dialog = await OpenSequenceDialog();
            var format = Tagged<ComboBox>(dialog, "export-format");
            var captions = Tagged<CheckBox>(dialog, "export-captions");
            var mode = Tagged<ComboBox>(dialog, "export-quality-mode");
            var quality = Tagged<TextBox>(dialog, "export-quality-value");
            if (format.SelectedIndex != 0 || format.ItemCount != ExportFormat.All.Length ||
                captions.IsChecked != true || !captions.IsEnabled ||
                mode.SelectedIndex != 0 || mode.ItemCount != 4 || quality.Text != "18" ||
                !dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.Text == Local("CRF（0–51）", "CRF (0–51)")))
                throw new Exception("Sequence export H264 CRF default");
            dialog.VideoCodec.SelectedItem = "VP9";
            if (dialog.Confirm.IsEnabled || !dialog.ErrorMessage.Text!.Contains("VP9"))
                throw new Exception("MP4/VP9 accepted");
            dialog.VideoCodec.SelectedItem = "HEVC";
            dialog.AudioCodec.SelectedItem = "Opus";
            if (dialog.Confirm.IsEnabled || !dialog.ErrorMessage.Text!.Contains("Opus"))
                throw new Exception("MP4/Opus accepted");
            dialog.AudioCodec.SelectedItem = "AAC";
            if (!dialog.Confirm.IsEnabled) throw new Exception("HEVC/AAC rejected");
            foreach (int choice in new[] { 3, 4, 5, 6, 7, 8 })
            {
                format.SelectedIndex = choice;
                dialog.UpdateLayout();
                if (captions.IsEnabled != (choice < 5) || quality.IsEffectivelyVisible != (choice == 3))
                    throw new Exception($"Export options for format {choice}");
            }
            format.SelectedIndex = 2;
            dialog.UpdateLayout();
            if (captions.IsEnabled || captions.IsChecked != false || quality.IsEffectivelyVisible)
                throw new Exception("Wave export captions or quality");
            format.SelectedIndex = 1;
            dialog.UpdateLayout();
            if (!captions.IsEnabled || captions.IsChecked != true || quality.IsEffectivelyVisible)
                throw new Exception("ProRes export options");
            format.SelectedIndex = 0;
            dialog.UpdateLayout();
            if (!captions.IsEnabled || captions.IsChecked != true || !quality.IsEffectivelyVisible)
                throw new Exception("H264 export options");
            quality.Text = "21";
            dialog.Destination.Text = video;
            Press(Tagged<Button>(dialog, "export-cancel"));
            if (Delivery.IsVisible || requested.Count != 0 || exports.Count != 0 || picking)
                throw new Exception("Sequence export cancel");
            dialog = await OpenSequenceDialog(false);
            if (dialog.Destination.Text != video || dialog.Quality.Text != "21") throw new Exception("Lost delivery draft");
            Console.WriteLine("DELIVERY_DRAFT_OK");

            dialog = await OpenSequenceDialog();
            mode = Tagged<ComboBox>(dialog, "export-quality-mode");
            quality = Tagged<TextBox>(dialog, "export-quality-value");
            mode.SelectedIndex = 1;
            if (quality.Text != "18" ||
                !dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.Text == Local("CQP（0–51）", "CQP (0–51)")))
                throw new Exception("CQP mode selection");
            // Check validation feedback in the dialog.
            bool HasError() => dialog.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => !string.IsNullOrEmpty(text.Text) &&
                    text.Foreground is Avalonia.Media.ISolidColorBrush brush &&
                    brush.Color == Avalonia.Media.Colors.OrangeRed);
            int beforeRequested = requested.Count;
            foreach (string invalid in new[] { "52", "1.5", "-1", "abc" })
            {
                quality.Text = invalid;
                Press(Tagged<Button>(dialog, "export-confirm"));
                if (!dialog.IsVisible || !HasError() || requested.Count != beforeRequested ||
                    exports.Count != 0 || picking)
                    throw new Exception($"CQP validation accepted {invalid}");
            }
            chooseFile = op =>
            {
                requested.Add(op);
                return Task.FromResult<string?>(null);
            };
            quality.Text = "23";
            Press(Tagged<Button>(dialog, "export-confirm"));
            await Until(() => Delivery.IsVisible && !picking && requested.Count == beforeRequested + 1,
                "Valid CQP rejected");
            if (requested[^1] != Operation.Video || exports.Count != 0)
                throw new Exception("CQP did not start H264 export");
            chooseFile = op =>
            {
                requested.Add(op);
                return PathFor(op);
            };

            requested.Clear();
            dialog = await OpenSequenceDialog();
            format = Tagged<ComboBox>(dialog, "export-format");
            captions = Tagged<CheckBox>(dialog, "export-captions");
            mode = Tagged<ComboBox>(dialog, "export-quality-mode");
            quality = Tagged<TextBox>(dialog, "export-quality-value");
            if (format.SelectedIndex != 0 || captions.IsChecked != true ||
                mode.SelectedIndex != 0 || quality.Text != "18")
                throw new Exception("Default H264 export changed");
            Press(Tagged<Button>(dialog, "export-queue"));
            await Wait(true);
            if (exports.Count != 1 || !requested.SequenceEqual([Operation.Video]))
                throw new Exception("Default H264 export did not start");
            var originalJob = exportHistory.Last();
            BuildDelivery(originalJob);
            StartQueue();
            if (!originalJob.Parked || JobQueue.Start.IsEnabled) throw new Exception("Started while editing queue");
            UpdateLayout();
            dialog = (Oak.Views.SequenceExportView)ExportSlot.Content!;
            Tagged<TextBox>(dialog, "export-quality-value").Text = "21";
            Press(Tagged<Button>(dialog, "export-queue"));
            await Until(() => !picking && originalJob.Done && exports.Count == 1, "Queue edit did not finish");
            if (exportHistory.Last() is not { Parked: true, Draft: { } updated } ||
                updated.Values[0] != "21" || updated.Path != video || File.Exists(video))
                throw new Exception("Edited snapshot lost its settings or started early");
            Console.WriteLine("QUEUE_EDIT_OK");
            dialog = await OpenSequenceDialog();
            Press(Tagged<Button>(dialog, "export-confirm"));
            await Until(() => Delivery.IsVisible && !picking &&
                status.Text?.Contains(Path.GetFileName(video)) == true, "Duplicate output status");
            if (exports.Count != 1 || !requested.SequenceEqual([Operation.Video, Operation.Video]))
                throw new Exception("Duplicate output queued");
            Close();
            if (windowClosed) throw new Exception("Closed during export");
            exports.Keys.Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Wait();
            if (status.Text?.StartsWith(Labels.Cancelled) != true || File.Exists(video) || File.Exists(audio)) throw new Exception($"Cancel {status.Text}");

            requested.Clear();
            dialog = await OpenSequenceDialog();
            Press(Tagged<Button>(dialog, "export-queue"));
            await Until(() => Delivery.IsVisible && !picking && exports.Count == 1, "Missing video export");
            dialog = await OpenSequenceDialog();
            format = Tagged<ComboBox>(dialog, "export-format");
            captions = Tagged<CheckBox>(dialog, "export-captions");
            format.SelectedIndex = 2;
            dialog.UpdateLayout();
            if (captions.IsEnabled || captions.IsChecked != false ||
                Tagged<TextBox>(dialog, "export-quality-value").IsEffectivelyVisible)
                throw new Exception("Wave export options");
            Press(Tagged<Button>(dialog, "export-queue"));
            await Until(() => Delivery.IsVisible && !picking && exports.Count == 2, "Missing queued audio");
            if (exports.Count != 2) throw new Exception("Missing queued audio");
            exports.Keys.Single(b => Equals(ToolTip.GetTip(b), audio))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            dialog = await OpenSequenceDialog();
            captions = Tagged<CheckBox>(dialog, "export-captions");
            if (captions.IsChecked != true || !captions.IsEnabled)
                throw new Exception("Clean export captions default");
            captions.IsChecked = false;
            Press(Tagged<Button>(dialog, "export-confirm"));
            await Until(() => Delivery.IsVisible && !picking && exportHistory.Last().Path == clean,
                "Queue missing snapshot");
            if (!exportHistory.TakeLast(3).Select(j => j.Path).SequenceEqual([video, audio, clean]))
                throw new Exception("Wrong snapshot order");
            await Until(() => exportHistory.Last().Done, "Immediate export waited for parked job");
            if (File.Exists(video) || exportHistory[^3].Gate.Task.IsCompleted) throw new Exception("Unexpected queue release");
            StartQueue();
            await Wait();
            if (File.Exists(audio) || new FileInfo(video).Length == 0) throw new Exception("Isolated cancellation");
            if (!requested.SequenceEqual([Operation.Video, Operation.Wave, Operation.CleanVideo]))
                throw new Exception($"Export operation mapping {string.Join(',', requested)}");
            // Count bright pixels in the rendered result.
            static int WhitePixels(string path)
            {
                using var decoder = new VideoDecoder(path);
                using var frame = decoder.DecodeRgbaFloat(new(1, 5));
                int white = 0;
                frame.ReadPixels((rgba, stride) =>
                {
                    for (int y = 0; y < frame.Height; y++)
                        for (int x = 0; x < frame.Width; x++)
                            if (rgba[y * stride + x * 4 + 1] > .7f) white++;
                });
                return white;
            }
            requested.Clear();
            dialog = await OpenSequenceDialog();
            format = Tagged<ComboBox>(dialog, "export-format");
            captions = Tagged<CheckBox>(dialog, "export-captions");
            format.SelectedIndex = 1;
            if (Tagged<ComboBox>(dialog, "export-video-codec").SelectedItem as string != "H.264" ||
                Tagged<ComboBox>(dialog, "export-audio-codec").SelectedItem as string != "AAC")
                throw new Exception("MOV lost compatible MP4 codecs");
            Tagged<ComboBox>(dialog, "export-video-codec").SelectedItem = "ProRes 422";
            Tagged<ComboBox>(dialog, "export-audio-codec").SelectedItem = "PCM";
            dialog.UpdateLayout();
            if (!captions.IsEnabled || captions.IsChecked != true ||
                Tagged<TextBox>(dialog, "export-quality-value").IsEffectivelyVisible)
                throw new Exception("ProRes export options");
            Press(Tagged<Button>(dialog, "export-confirm"));
            await Wait();
            if (!requested.SequenceEqual([Operation.ProRes]))
                throw new Exception("ProRes operation mapping");
            if (WhitePixels(master) < 60) throw new Exception("Missing MOV captions");
            var after = document.ReadCaptions(id).Tracks.Single();
            if (WhitePixels(video) < 60 || WhitePixels(clean) != 0 || position != EditHistory.Position ||
                original.Id != after.Id || original.Visible != after.Visible || !original.Cues.SequenceEqual(after.Cues))
                throw new Exception("Caption preset or timeline was changed");
            requested.Clear();
            dialog = await OpenSequenceDialog();
            format = Tagged<ComboBox>(dialog, "export-format");
            captions = Tagged<CheckBox>(dialog, "export-captions");
            format.SelectedIndex = 2;
            dialog.UpdateLayout();
            if (captions.IsEnabled || captions.IsChecked != false ||
                Tagged<TextBox>(dialog, "export-quality-value").IsEffectivelyVisible)
                throw new Exception("Wave export options");
            Press(Tagged<Button>(dialog, "export-confirm"));
            await Wait();
            if (!requested.SequenceEqual([Operation.Wave]))
                throw new Exception("Wave operation mapping");
            if (new FileInfo(audio).Length == 0 || !status.Text!.Contains(audio)) throw new Exception("Audio export");
            // Reuse one destination through both prompt outcomes. A cancelled
            // export must leave the sentinel intact and no temporary files.
            File.WriteAllText(audio, "previous file");
            foreach (bool confirm in new[] { false, true })
            {
                requested.Clear();
                dialog = await OpenSequenceDialog();
                format = Tagged<ComboBox>(dialog, "export-format");
                format.SelectedIndex = 2;
                dialog.UpdateLayout();
                Press(Tagged<Button>(dialog, "export-confirm"));
                await Until(() => OwnedWindows.Any(w => Equals(w.Tag, "export-overwrite")), "Missing overwrite prompt");
                var prompt = OwnedWindows.Single(w => Equals(w.Tag, "export-overwrite"));
                prompt.UpdateLayout();
                Press(Tagged<Button>(prompt, confirm ? "export-overwrite-confirm" : "export-overwrite-cancel"));
                await Wait();
                if (!requested.SequenceEqual([Operation.Wave]) || folder.EnumerateFileSystemInfos().Count() != 4 ||
                    (confirm ? new FileInfo(audio).Length <= 13 : File.ReadAllText(audio) != "previous file"))
                    throw new Exception($"Wave replacement {confirm} failed: {status.Text}");
            }
            Console.WriteLine("EXPORT_OVERWRITE_UI_OK");
            Change(() => document.WorkArea(id, new Rational(1, 5), new Rational(3, 5), true));
            string segment = Path.Combine(folder.FullName, "segment.mp4");
            dialog = await OpenSequenceDialog();
            var slider = Tagged<Slider>(dialog, "export-preview-slider");
            long initialFrame = sequenceViewer.Position;
            slider.Value = 5;
            await Until(() => Tagged<Image>(dialog, "export-preview-image").Source != null, "No export preview");
            if (sequenceViewer.Position != initialFrame) throw new Exception("Export preview moved playhead");
            var marks = Tagged<ComboBox>(dialog, "export-range");
            if (!marks.IsEnabled) throw new Exception("Missing marked range");
            marks.SelectedIndex = 1;
            Tagged<ComboBox>(dialog, "export-preset").SelectedIndex = 2;
            Tagged<CheckBox>(dialog, "export-audio").IsChecked = false;
            if (Tagged<ComboBox>(dialog, "export-aac").IsEnabled ||
                Tagged<TextBox>(dialog, "export-quality-value").Text != "23")
                throw new Exception("Export preset or audio settings");
            Tagged<TextBox>(dialog, "export-path").Text = segment;
            Press(Tagged<Button>(dialog, "export-queue"));
            await Until(() => !picking && exports.Count == 1, "Job not queued");
            var queued = exportHistory.Last();
            var queueWindow = JobQueue;
            queueWindow.UpdateLayout();
            if (queued.State != ExportState.Waiting || queued.Settings.IncludeAudio ||
                !queued.Duration.Equals(new Rational(2, 5)) || File.Exists(segment))
                throw new Exception("Job started before queue confirmation or lost settings");
            SelectPage("edit");
            var queueMenu = ((MenuItem)menu.Items[0]!).Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, Local("导出队列…", "Export queue…")));
            queueMenu.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            queueWindow = JobQueue;
            queueWindow.UpdateLayout();
            Press(Tagged<Button>(queueWindow, "export-queue-start"));
            await Wait();
            if (queued.State != ExportState.Completed || queued.Progress != 1 ||
                !queued.Done || !File.Exists(segment)) throw new Exception($"Queue export {queued.Error}");
            ShowExportQueue(queued);
            Press(Tagged<Button>(queueWindow, "export-queue-remove"));
            if (exportHistory.Contains(queued) || !File.Exists(segment)) throw new Exception("Remove job");
            // A new file appearing after enqueue must not be overwritten.
            string conflict = Path.Combine(folder.FullName, "occupied.mp4");
            var held = Export(id, conflict, ExportPreset.H264, true, null, queueOnly: true);
            var failed = exportHistory.Last();
            File.WriteAllText(conflict, "keep");
            StartQueue();
            await held;
            if (failed.State != ExportState.Failed || string.IsNullOrEmpty(failed.Error) ||
                File.ReadAllText(conflict) != "keep") throw new Exception("Export conflict handling");
            var cancelled = Export(id, Path.Combine(folder.FullName, "cancel.mp4"), ExportPreset.H264,
                true, null, queueOnly: true);
            var waiting = exportHistory.Last();
            Press(Tagged<Button>(queueWindow, "export-queue-cancel"));
            await cancelled.WaitAsync(TimeSpan.FromSeconds(5));
            if (waiting.State != ExportState.Cancelled || File.Exists(waiting.Path))
                throw new Exception("Cancel queued job");
            Press(queueWindow.ClearCompleted);
            if (!exportHistory.Contains(waiting) || !exportHistory.Contains(failed) ||
                exportHistory.Any(job => job.State == ExportState.Completed) || !File.Exists(video))
                throw new Exception("Clearing successful history affected other jobs or files");
            Console.WriteLine("QUEUE_CLEANUP_OK");
            SelectPage("edit");
            await VerifyHandles(id);
            Console.WriteLine("EXPORT_UI_OK");
        }
        finally { chooseFile = ChooseFile; folder.Delete(true); }
    }
}

internal sealed partial class Workspace
{
    /// <summary>Exercise remote project library operations.</summary>
    internal async Task VerifyRemoteLibrary()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        string address = Environment.GetEnvironmentVariable("OAK_TEST_PG_URL") ?? throw new Exception("Missing isolated test library");
        Environment.SetEnvironmentVariable("OAK_TEST_PG_URL", null);
        string? trusted = Environment.GetEnvironmentVariable("PGSSLROOTCERT");
        if (trusted != null)
        {
            // A connection without the private CA must fail, without leaking
            // the input through the native worker's diagnostic stream.
            try
            {
                Environment.SetEnvironmentVariable("PGSSLROOTCERT", Path.Combine(WorkspaceState, "no-such-ca.crt"));
                await ConnectRemote(new LibraryTarget(PostgresLibrary.Parse(address.Split('?')[0] + "?sslmode=verify-full")));
                if (targetLibrary != null || status.Text?.Contains(address) == true)
                    throw new Exception("TLS verification or redaction failed");
            }
            finally { Environment.SetEnvironmentVariable("PGSSLROOTCERT", trusted); }
        }
        preferences = preferences with { StartWithPostgres = true, PostgresBookmark = "postgres://test@localhost/fixture" };
        await RestoreLibrary();
        var dialog = OwnedWindows.Single();
        dialog.UpdateLayout();
        var serviceAddress = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-service"));
        var serviceUser = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-user"));
        var serviceConnect = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault);
        serviceAddress.Text = "http://203.0.113.7";
        serviceUser.Text = "oak";
        serviceConnect.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await opening!;
        if (!serviceConnect.IsEnabled) throw new Exception("External service warning left Connect disabled");
        // The dialog opens on the management service form, with the service
        // password masked and the connection string form one toggle away.
        if (dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-address")).IsEffectivelyVisible ||
            dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-service")).PasswordChar != '\0' ||
            dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-service-password")).PasswordChar == '\0')
            throw new Exception("Remote library service form");
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "pg-mode"))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        dialog.UpdateLayout();
        var field = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-address"));
        var connect = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault);
        if (dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, "pg-destination")).Text != "localhost:5432/fixture")
            throw new Exception("Missing server identity before password entry");
        if (field.Text != preferences.PostgresBookmark ||
            dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-password")).PasswordChar == '\0')
            throw new Exception("PostgreSQL startup preference");
        if (field.PasswordChar != '\0') throw new Exception("Masked server address");
        var secret = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Tag, "pg-password"));
        secret.Text = "test-only";
        field.Text = "invalid";
        if (!string.IsNullOrEmpty(secret.Text)) throw new Exception("Password followed edited address");
        connect.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (!dialog.IsVisible) throw new Exception("Invalid address accepted");
        var initialLabel = connect.Content;
        field.Text = "postgres://oak@[2001:db8::1]/fixture";
        connect.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await opening!;
        if (!dialog.IsVisible || Equals(initialLabel, connect.Content)) throw new Exception("Missing external database warning");
        field.Text = address;
        connect.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await opening!;
        if (targetLibrary is not { Remote: true } target) throw new Exception("Cannot list PostgreSQL library " + status.Text);
        string title = $"测试 🎬 {Guid.NewGuid():N}";
        await WriteLibrary(target.Path, "new", title);
        var button = projects.Children.OfType<Button>().SingleOrDefault(b => AutomationProperties.GetName(b) == title) ?? throw new Exception("Missing PostgreSQL row " + status.Text);
        // Invoke the chosen remote row action.
        async Task InvokeRow(int index)
        {
            ((MenuItem)button.ContextMenu!.Items[index]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await opening!;
        }
        await InvokeRow(3);
        var confirm = OwnedWindows.Single();
        confirm.UpdateLayout();
        var remove = confirm.GetVisualDescendants().OfType<Button>().Single(b => !b.IsCancel);
        remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await opening!;
        if (projects.Children.OfType<Button>().Any(b => AutomationProperties.GetName(b) == title)
            || !Directory.EnumerateFiles(Path.Combine(WorkspaceState, "library-backups"), "*.ove").Any())
            throw new Exception("Confirmed deletion did not back up and refresh");
        await WriteLibrary(target.Path, "new", title);
        button = projects.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == title);
        await InvokeRow(5);
        if (projectRows.Single(r => r.Button == button).Summary is not string details || !details.Contains('\n')) throw new Exception("Remote details missing");
        string uuid = (string)button.Tag!;
        await InvokeRow(DuplicateProjectAction);
        var copy = projects.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == title + " (copy)");
        string copyId = (string)copy.Tag!;
        if (copyId == uuid) throw new Exception("Copy reused the original project identity");
        var copyHead = await RemoteRead(target, "head", copyId, r => new LibraryRevision(copyId, r.ReadInt64(), r.ReadInt64()));
        await WriteLibrary(target.Path, "delete", copyId, expected: title + " (copy)", confirmed: copyHead);
        button = projects.Children.OfType<Button>().Single(b => Equals(b.Tag, uuid));
        var token = await RemoteRead(target, "head", uuid, r => new LibraryRevision(uuid, r.ReadInt64(), r.ReadInt64()));
        var cancelled = OpenRemote(target, new(uuid, title), true);
        SendKey(this, Key.Escape, KeyModifiers.None);
        await cancelled;
        if (HasWriterLease || document != null || picking || CancelTransfer.IsVisible || status.Text != Labels.Cancelled)
            throw new Exception("Cancelled PostgreSQL checkout retained state");
        Console.WriteLine("PG_CANCEL_OPEN_OK");
        var competitor = Guid.NewGuid();
        await LeaseRequest(target, token, competitor, "acquire");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await opening!;
        if (contention.Content is not StackPanel choices || document != null) throw new Exception("Missing remote retry");
        await LeaseRequest(target, token, competitor, "release");
        ((Button)choices.Children[0]).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await opening!;
        if (!HasWriterLease || document == null || document.ProjectName != title) throw new Exception("Remote open failed " + status.Text);
        if (Title != $"{title} — Oak") throw new Exception("Unexpected project title " + Title);
        var revision = liveRevision;
        var other = Guid.NewGuid();
        try
        {
            await LeaseRequest(target, revision, other, "acquire");
            throw new Exception("Duplicate remote lease");
        }
        catch (LibraryBusy) { }
        await VerifyLockedDelete(target, revision, title);
        Create();
        var composition = new Oak.Application.AutonomousTools(document, document.Sequences.Single(), false, true);
        composition.Call("composition_create", new() { ["name"] = "共享合成", ["seconds"] = 3 });
        composition.Call("composition_add_text", new() { ["scene"] = 0, ["text"] = "第一位编辑者" });
        string expectedEffects = document.EffectsSnapshot;
        if (expectedEffects.Length == 0) throw new Exception("Missing composition before remote save");
        if (!await SaveLive() || document.Dirty || liveRevision.Sequence <= revision.Sequence)
            throw new Exception("Remote commit failed " + status.Text);
        await RenewWriter(target, liveRevision, writerSession);
        if (!HasWriterLease) throw new Exception("Remote renewal failed");
        DetachLibrary();
        await LeaseRequest(target, liveRevision, other, "acquire");
        await LeaseRequest(target, liveRevision, other, "release");
        byte[] bytes = await RemoteRead(target, "read", revision.Uuid, r =>
        {
            if (r.ReadInt64() != revision.Row || r.ReadInt64() != liveRevision.Sequence) throw new Exception("Remote row changed");
            return r.ReadBytes(checked((int)(r.BaseStream.Length - r.BaseStream.Position)));
        });
        using var saved = EditorSession.RestoreOve(bytes);
        if (saved.EffectsSnapshot() != expectedEffects)
            throw new Exception("Composition changed during PostgreSQL writer handoff");
        if (saved.VideoSequences().Count != 1 || target.Path.Contains('@') || status.Text?.Contains(address) == true)
            throw new Exception("PostgreSQL library round trip");
        if (bytes.AsSpan().IndexOf("quercusdb+pg://"u8) >= 0) throw new Exception("Embedded connection string");
        string export = Path.Combine(WorkspaceState, Guid.NewGuid().ToString("N") + ".ove");
        await ApplyRow(target, "export", revision.Uuid, null, export, null);
        using var exported = EditorSession.RestoreOve(await File.ReadAllBytesAsync(export));
        if (exported.VideoSequences().Count != 1) throw new Exception("Bad remote export");
        try
        {
            await ApplyRow(target, "delete", revision.Uuid, null, export + ".old.ove", title, confirmed: revision);
            throw new Exception("Deleted a newer revision");
        }
        catch (IOException) { }
        string renamed = title + " 2";
        await ApplyRow(target, "rename", revision.Uuid, null, renamed, title);
        try
        {
            await ApplyRow(target, "delete", revision.Uuid, null, export + ".stale.ove", title, confirmed: liveRevision);
            throw new Exception("Deleted a renamed project");
        }
        catch (IOException) { }
        try
        {
            await ApplyRow(target, "delete", revision.Uuid, null, export, renamed, confirmed: liveRevision);
            throw new Exception("Deleted despite failed backup");
        }
        catch (IOException) { }
        await WriteLibrary(target.Path, "delete", revision.Uuid, expected: renamed, confirmed: liveRevision);
        var backup = Directory.GetFiles(Path.Combine(WorkspaceState, "library-backups"), "*.ove")
            .Single(f => f == lastLibraryBackup);
        if (status.Text?.Contains(revision.Uuid) == true || status.Text?.Contains(Path.GetFileName(backup)) == true)
            throw new Exception("Raw library identifiers shown in manager status");
        using var restored = EditorSession.RestoreOve(await File.ReadAllBytesAsync(backup));
        if (restored.VideoSequences().Count != 1) throw new Exception("Missing remote delete backup");
        Console.WriteLine("POSTGRES_LIBRARY_OK");
    }

    /// <summary>Check deletion feedback for an open project.</summary>
    private async Task VerifyLockedDelete(LibraryTarget target, LibraryRevision revision, string name)
    {
        try
        {
            string? backup = target.Remote ? Path.Combine(WorkspaceState, Guid.NewGuid().ToString("N") + ".ove") : null;
            await ApplyRow(target, "delete", revision.Uuid, null, backup, name, confirmed: revision);
            throw new Exception("Deleted a project held by a writer");
        }
        catch (IOException error) when (error.Message == LibraryDeleteFeedback.MessageForExitCode(
            LibraryDeleteFeedback.LockedExitCode, Local)) { }
        Console.WriteLine("LOCKED_DELETE_OK");
    }

    /// <summary>Exercise live project persistence and writer coordination.</summary>
    internal async Task VerifyLiveLibrary(bool testClose)
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        using var fixture = new LibraryTarget(Path.Combine(Path.GetTempPath(), "项目库.db"));
        if (!testClose)
        {
            var result = ShowNewProjectDialog(fixture);
            var form = OwnedWindows.OfType<Oak.Views.NewProjectView>().Single();
            form.UpdateLayout();
            if (form.Width != 460 || !form.LibraryInput.IsReadOnly || form.ProjectInput.Name != "project-name" ||
                form.WidthInput.Text != "1920" || form.HeightInput.Text != "1080" || !form.Confirm.IsDefault ||
                !form.Dismiss.IsCancel || string.IsNullOrEmpty(form.Title)) throw new Exception("New project layout");
            form.ProjectInput.Text = "工程";
            form.SequenceInput.Text = "序列";
            form.WidthInput.Text = "0";
            form.Confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (!form.IsVisible || string.IsNullOrEmpty(form.ErrorMessage.Text)) throw new Exception("Invalid size accepted");
            form.WidthInput.Text = "1280";
            form.Confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (await result is not { Name: "工程", SequenceName: "序列", Width: 1280, Height: 1080 })
                throw new Exception("New project values");
        }
        string path = await fixture.BackupAsync(Path.Combine(WorkspaceState, "live-fixture"));
        await LoadLibrary(path, false);
        var button = (Button)projects.Children[1];
        var competitor = Guid.NewGuid();
        var original = library!.Revision(0);
        if (testClose)
        {
            UpdateLayout();
            var create = shellBody.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "manager-create"));
            create.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var prompt = OwnedWindows.Single();
            prompt.UpdateLayout();
            // The redesigned dialog is labeled and exposes named project and
            // sequence fields plus resolution and frame rate presets.
            if (prompt.Title != Labels.NewProject) throw new Exception("Unlabeled new project dialog");
            _ = prompt.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "project-name");
            if (prompt.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "sequence-name").Text?.Length == 0 ||
                prompt.GetVisualDescendants().OfType<ComboBox>().Count() != 2)
                throw new Exception("Missing new project sequence fields");
            // Cancelling the dialog must not create a library row.
            prompt.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 100 && OwnedWindows.Count != 0; i++) await Task.Delay(20);
            if (OwnedWindows.Count != 0 || document != null || library == null || library.Projects.Count != 1)
                throw new Exception("Cancelled new project created a row");
            create.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            prompt = OwnedWindows.Single();
            prompt.UpdateLayout();
            prompt.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "project-name").Text = "Library header live";
            prompt.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await (opening ?? throw new Exception("Library header create did not start"));
            if (document == null || Title != "Library header live — Oak" || liveRevision.Uuid == original.Uuid)
                throw new Exception("Library header did not create and open a new row " + status.Text);
            var seeded = document.Sequences.Single();
            if (
                seeded.Name != Labels.SequenceName || seeded.Width != 1920 || seeded.Height != 1080 ||
                seeded.FrameRate.Numerator != 30 || seeded.FrameRate.Denominator != 1 || seeded.Interlaced)
                throw new Exception("New project did not seed the dialog sequence " + status.Text);
        }
        else
        {
            var cancelledOpen = OpenLive(library!, targetLibrary!, 0);
            if (!CancelTransfer.IsVisible) throw new Exception("No cancellation action during open");
            CancelTransfer.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await cancelledOpen;
            if (document != null || HasWriterLease || picking || CancelTransfer.IsVisible || status.Text != Labels.Cancelled)
                throw new Exception("Cancelled library open retained state");
            Console.WriteLine("CANCEL_OPEN_OK");
            await ApplyRow(targetLibrary!, "acquire", original.Uuid, null, "亿", null, original, competitor);
            SendKey(button, Key.Enter, KeyModifiers.None);
            await opening!;
        }
        if (!testClose)
        {
            if (contention.Content is not StackPanel choices || choices.Children.Count != 2 ||
                status.Text?.Contains("亿") != true || document != null || HasWriterLease)
                throw new Exception("Missing read-only option " + status.Text);
            using (var editor = EditorSession.RestoreOve(library.ReadProject(0)))
            {
                editor.CreateSequence("Saved during contention");
                await ApplyRow(targetLibrary!, "commit", original.Uuid, editor.CaptureOve(), null, null, original, competitor);
            }
            ((Button)choices.Children[0]).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await opening!;
            if (contention.Content is not StackPanel retry || document != null) throw new Exception("Lost retry after save");
            choices = retry;
            await LeaseRequest(targetLibrary!, original, competitor, "release");
            ((Button)choices.Children[0]).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await opening!;
            if (document?.Sequences.Single().Name != "Saved during contention" || liveRevision.Sequence <= original.Sequence)
                throw new Exception("Retry opened an obsolete version " + status.Text);
            string exchange = Path.Combine(WorkspaceState, "library-export.ove");
            File.WriteAllText(exchange, "old");
            var lease = writerSession;
            FileAction(Operation.Save, exchange, replacement: new ExportReplacement(exchange));
            if (!HasWriterLease || lease != writerSession || document.SavedPath != null || RevertPath != null)
                throw new Exception("Exchange export detached the library");
            using (var exported = EditorSession.RestoreOve(File.ReadAllBytes(exchange)))
                if (exported.VideoSequences().Single().Name != "Saved during contention")
                    throw new Exception("Wrong exchange snapshot");
            var previousName = document.ProjectName;
            var savedHead = liveRevision;
            await RenameLiveProject("编辑中的项目");
            if (document.ProjectName != "编辑中的项目" || Title != "编辑中的项目 — Oak" ||
                browserProjectName.Text != document.ProjectName || savedHead != liveRevision || !HasWriterLease)
                throw new Exception("Live rename " + status.Text);
            await RenameLiveProject(previousName);
            if (document.ProjectName != previousName) throw new Exception("Rename restore " + status.Text);
            if (!CanUndo || EditHistory.CanUndo) throw new Exception($"Missing database history {historyCursor}");
            SendKey(this, Key.Z);
            await opening!;
            if (document.Sequences.Count != 0 || !CanRedo || document.Dirty)
                throw new Exception($"Journal undo failed count={document.Sequences.Count} redo={CanRedo} dirty={document.Dirty} cursor={historyCursor}/{historyLimit} " + status.Text);
            SendKey(this, Key.Y);
            await opening!;
            if (document.Sequences.Single().Name != "Saved during contention" || CanRedo || document.Dirty)
                throw new Exception("Journal redo failed " + status.Text);
            Create();
            if (!await SaveLive() || document.Sequences.Count != 2) throw new Exception("Local edit after replay");
            SendKey(this, Key.Z);
            await opening!;
            if (!await SaveLive() || document.Sequences.Count != 1) throw new Exception($"Local undo after replay {status.Text} {document.Sequences.Count} {EditHistory.Position} {HasWriterLease} {picking}");
            foreach (var (key, count) in new[] { (Key.Z, 0), (Key.Y, 1), (Key.Y, 2), (Key.Z, 1) })
            {
                SendKey(this, key);
                await opening!;
                if (document.Sequences.Count != count || document.Dirty)
                    throw new Exception($"Replay boundary {key} expected={count} got={document.Sequences.Count} {status.Text}");
            }
            var host = document.Sequences.Single().Id;
            var originalCaptions = document.ReadCaptions(host);
            var editedCaptions = originalCaptions.AddTrack("S1").Insert(0, 0, 10, "Persist");
            Change(() => document.ReplaceCaptions(host, originalCaptions, editedCaptions));
            if (!await SaveLive() || !CanUndo) throw new Exception("Caption autosave failed " + status.Text);
            using (var check = await LibrarySnapshot.CreateAsync(path))
            {
                int i = check.Projects.ToList().FindIndex(p => p.Uuid == liveRevision.Uuid);
                using var restored = EditorSession.RestoreOve(check.ReadProject(i));
                if (restored.ReadCaptions(restored.VideoSequences().Single().Id).Tracks.Single().Cues.Single().Text != "Persist")
                    throw new Exception("Missing saved caption");
            }
            foreach (var key in new[] { Key.Z, Key.Y, Key.Z })
            {
                SendKey(this, key);
                await opening!;
                if (!await SaveLive() || document.ReadCaptions(document.Sequences.Single().Id).Tracks.Count != (key == Key.Y ? 1 : 0))
                    throw new Exception("Caption journal boundary " + status.Text);
            }
            Console.WriteLine("JOURNAL_UNDO_OK");
        }
        if (!HasWriterLease || document == null) throw new Exception("Missing live project " + status.Text);
        try
        {
            await LeaseRequest(targetLibrary!, liveRevision, Guid.NewGuid(), "acquire");
            throw new Exception("Acquired two concurrent writer leases");
        }
        catch (LibraryBusy) { }
        await VerifyLockedDelete(targetLibrary!, liveRevision, document.ProjectName);
        Create();
        if (testClose)
        {
            // The edit itself must start the writer without Ctrl+S or a timer tick.
            if (pendingCommit == null) throw new Exception("Edit was not queued");
            await pendingCommit.WaitAsync(TimeSpan.FromSeconds(15));
            var opened = liveRevision;
            if (document.Dirty || !HasWriterLease) throw new Exception("Timed checkpoint " + status.Text);
            Create();
            Close();
            for (int i = 0; i < 250 && !windowClosed; i++) await Task.Delay(40);
            if (!windowClosed || HasWriterLease) throw new Exception("Pending close " + status.Text);
            using var saved = await LibrarySnapshot.CreateAsync(path);
            int index = saved.Projects.ToList().FindIndex(project => project.Uuid == opened.Uuid);
            if (index < 0) throw new Exception("Header project missing after close");
            using var session = EditorSession.RestoreOve(saved.ReadProject(index));
            if (session.VideoSequences().Count != 3) throw new Exception("Last edit on close missing");
            using var pin = new LibraryTarget(path);
            await LeaseRequest(pin, saved.Revision(index), competitor, "acquire");
            await LeaseRequest(pin, saved.Revision(index), competitor, "release");
            Console.WriteLine("LIBRARY_CLOSE_OK");
            return;
        }
        var beforeEdits = liveRevision.Sequence;
        var first = pendingCommit ?? throw new Exception("Missing initial commit");
        Create();
        if (!await first || !document.Dirty) throw new Exception("Lost intervening edit " + status.Text);
        SendKey(this, Key.S);
        for (int i = 0; i < 250 && picking; i++) await Task.Delay(20);
        if (document.Dirty || picking) throw new Exception("Ctrl+S failed " + status.Text);
        using var stored = await LibrarySnapshot.CreateAsync(path);
        if (liveRevision.Sequence != beforeEdits + 2) throw new Exception("Rapid edits coalesced");
        if (stored.Revision(0) != liveRevision) throw new Exception("Library revision mismatch");
        using (var reopened = EditorSession.RestoreOve(stored.ReadProject(0)))
            if (reopened.VideoSequences().Count != 3) throw new Exception("Lost library changes");
        // A delayed acknowledgement must not let our stale revision win.
        nextHeartbeat = 0;
        Heartbeat();
        await renewing!;
        if (writerSession == Guid.Empty) throw new Exception("Heartbeat failed " + status.Text);
        // Simulate a remote commit whose acknowledgement never reached this editor.
        document.Edited -= QueueEdit;
        Create();
        await ApplyRow(targetLibrary!, "commit", liveRevision.Uuid, document.LibraryCopy(), null, null, liveRevision);
        document.Edited += QueueEdit;
        Create();
        if (await SaveLive() || HasWriterLease || !document.Dirty)
            throw new Exception("Conflict lost local edits");
        using var fresh = await LibrarySnapshot.CreateAsync(path);
        using (var reopened = EditorSession.RestoreOve(fresh.ReadProject(0)))
            if (reopened.VideoSequences().Count != 4) throw new Exception("Overwrote external changes");
        using var released = LibraryLease.Acquire(WorkspaceState, targetLibrary!, liveRevision.Uuid);
        Console.WriteLine("LIBRARY_LIVE_OK");
    }
}

internal sealed partial class Workspace
{
    /// <summary>Verify UHD rendering against fixture pixels.</summary>
    internal async Task VerifyUhd()
    {
        Begin(EditorSession.Create());
        ApplyPreviewDefaults(preferences with { UseProxyMedia = false, Width = 640, Height = 360 });
        width.Text = "3840";
        height.Text = "2160";
        Create();
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_UHD")!);
        ShowSource(document.Sources.Single());
        AppendMedia(document.Sources.Single());
        await Task.WhenAll(sourceViewer.Pending, sequenceViewer.Pending);
        await sourceViewer.VerifyRaster(1920, 1080);
        await sourceViewer.VerifyRaster(3840, 2160, 0);
        await sourceViewer.VerifyNativeZoom();
        await sourceViewer.VerifyRaster(960, 540, 2);
        editBoundary = 30;
        await sequenceViewer.VerifyRaster(1920, 1080);
        await sequenceViewer.VerifyRaster(960, 540, 2);
        if (editBoundary != 30) throw new Exception("Resize changed insertion boundary");
        var id = document.Sources.Single().Id;
        // Read the first frame from the active sequence.
        async Task<ReadOnlyMemory<float>> Read() =>
            (await document.RenderAsync(ActiveSequence.Id, new(0, 1), 1280, 720, default)).Pixels;
        var original = await Read();
        await EncodeProxy(id);
        if (document.Proxy(id) is not { State: ProxyState.Ready } generated ||
            generated.Enabled != preferences.EnableGenerated)
            throw new Exception("Incorrect generated proxy state " + status.Text);
        if (!generated.Enabled) document.EnableProxy(id, true);
        if (document.Proxy(id) is not { State: ProxyState.Ready, Enabled: true })
            throw new Exception("Missing test proxy " + status.Text);
        ApplyPreviewDefaults(preferences with { UseProxyMedia = true });
        await sequenceViewer.Pending;
        await sourceViewer.VerifyRaster(640, 360);
        await sourceViewer.VerifyRaster(320, 180, 1);
        await sourceViewer.VerifyRaster(160, 90, 2);
        await sequenceViewer.VerifyRaster(3840, 2160);
        await sequenceViewer.VerifyRaster(1920, 1080, 1);
        var proxy = await Read();
        if (original.Span.SequenceEqual(proxy.Span)) throw new Exception("Generated proxy was not used");
        await sequenceViewer.CacheFrames(0, 1, _ => { }, default);
        sequenceViewer.Seek(0);
        sequenceViewer.ClickPlay();
        for (int i = 0; i < 500 && transport.Queued == 0; i++) await Task.Delay(20);
        if (transport.Queued == 0) throw new Exception("No audio " + status.Text);
        ToggleProxyPreview();
        if (preferences.UseProxyMedia || transport.Active != sequenceViewer || sequenceViewer.CachedFrames != 0)
            throw new Exception("Switch to original footage interrupted transport or reused stale proxy cache");
        long before = transport.Underruns;
        // Delay replenishment beyond the initial audio queue while the private
        // PipeWire sink keeps consuming samples. No manual resume is allowed.
        Thread.Sleep(1100);
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(45));
        await sequenceViewer.Pending;
        if (transport.Underruns <= before || sequenceViewer.Position != 29 || transport.Queued != 0)
            throw new Exception($"Underrun recovery {transport.Underruns - before} {sequenceViewer.Position} {status.Text}");
        await sequenceViewer.VerifyRaster(960, 540);
        var restored = await Read();
        if (!original.Span.SequenceEqual(restored.Span)) throw new Exception("Original footage not restored");
        Console.WriteLine($"UHD_RECOVERY_OK underrun={transport.Underruns - before} frame={sequenceViewer.Position}");
    }
}

internal sealed partial class Viewer
{
    /// <summary>Exercise overlay behavior before CPU pixels are available.</summary>
    internal async Task VerifyMissingOverlayFrame(Sequence target, Action select)
    {
        var picture = Volatile.Read(ref image) ?? throw new Exception("Missing overlay test frame");
        if (!CanBeginOverlay(target)) throw new Exception("Overlay test frame is not ready");
        Volatile.Write(ref image, picture with { Frame = picture.Frame with { Pixels = ReadOnlyMemory<float>.Empty } });
        long previous = RequestedTag;
        select();
        if (EditingOverlay || RequestedTag != previous + 1)
            throw new Exception("Missing CPU pixels did not defer overlay to one redraw");
        await Pending;
        IdleOverlay();
        if (!EditingOverlay) throw new Exception("Valid CPU frame did not release deferred overlay");
    }

    /// <summary>Check interactive overlay size constraints.</summary>
    internal void VerifyOverlayLimits()
    {
        var control = overlay ?? throw new Exception("Missing interact");
        foreach (var (w, h, x, y, t) in new (int, int, double, double, double)[]
        {
            (0,1,1,1,0), (4097,1,1,1,0), (1,0,1,1,0), (1,4097,1,1,0), (4096,4096,1,1,0),
            (1,1,0,1,0), (1,1,1,-1,0), (1,1,double.NaN,1,0), (1,1,1,double.PositiveInfinity,0),
            (1,1,1,1,double.NaN)
        })
        {
            try { control.Draw(w, h, x, y, t); throw new Exception("Invalid overlay viewport accepted"); }
            catch (ArgumentException) { }
        }
        foreach (Key key in new[] { Key.Up, Key.Down, Key.Left, Key.Delete, Key.Back, Key.Enter, Key.A, Key.F6 })
        {
            var e = new KeyEventArgs { Key = key, KeySymbol = key == Key.A ? "a" : null };
            OverlayKey(e, true);
            OverlayKey(e, false);
            if (key == Key.F6 && e.Handled) throw new Exception("Unknown OFX key consumed");
        }
    }

    /// <summary>Verify available playback rate choices.</summary>
    internal void VerifyFpsMenu(bool sequence)
    {
        var screen = Children.OfType<Border>().Single(b => b.ContextMenu != null);
        if (screen.Background is not Avalonia.Media.ISolidColorBrush matte ||
            matte.Color != Avalonia.Media.Color.FromRgb(51, 51, 51) ||
            screen.Padding != default || screen.BorderThickness != default ||
            scope.Background != Avalonia.Media.Brushes.Black)
            throw new Exception("Viewer surround must be neutral and preserve the viewport");
        var items = screen.ContextMenu!.Items.OfType<MenuItem>().Where(i => i.ToggleType == MenuItemToggleType.CheckBox).ToArray();
        if (!sequence && items.Length == 0) return;
        if (!sequence || items.Length != 1 || fpsDisplay.IsVisible) throw new Exception("Unexpected FPS menu");
        foreach (bool enabled in new[] { true, false })
        {
            items[0].IsChecked = enabled;
            items[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            if (fpsDisplay.IsVisible != enabled) throw new Exception("FPS visibility");
        }
    }

    /// <summary>Exercise native-size viewer scaling.</summary>
    internal async Task VerifyNativeZoom()
    {
        zoom.SelectedIndex = 1;
        UpdateLayout();
        if (Math.Abs(plane.Width * RenderScale() - width) > .01 ||
            Math.Abs(plane.Height * RenderScale() - height) > .01 || native.Content != plane)
            throw new Exception("Native zoom does not match physical pixels");
        native.Offset = new(100, 50);
        await VerifyRaster(width, height);
        zoom.SelectedIndex = 0;
        UpdateLayout();
        if (fit.Child != plane) throw new Exception("Fit did not restore presentation");
        await VerifyRaster(width, height);
    }

    /// <summary>Check rendering dimensions against the selected resolution.</summary>
    internal async Task VerifyRaster(int w, int h, int choice = -1)
    {
        if (choice >= 0)
            ((MenuItem)ResolutionOptions().Items[choice]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        for (int i = 0; i < 600; i++)
        {
            if (Displayed && image?.Frame.Width == w && image.Frame.Height == h)
            {
                Console.WriteLine($"RASTER_OK {w}x{h}");
                return;
            }
            await Task.Delay(30);
        }
        throw new Exception($"Expected {w}x{h}, saw {image?.Frame.Width}x{image?.Frame.Height} tag={tag} shown={shown?.Tag} visible={plane.IsEffectivelyVisible} {plane.Bounds}");
    }
}
