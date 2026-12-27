using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class TimelineView : DockPanel
{
    private readonly ProjectDocument project;
    private double pixelsPerSecond = 96;
    private long frame;
    private Sequence? loaded;
    private Rational duration;
    private IReadOnlyList<TimelineTrack> snapshot = [];
    private readonly TextBlock scale = new() { VerticalAlignment = VerticalAlignment.Center };
    private double RowHeight = 54;
    private const double RulerHeight = 32;
    private readonly Action<long> seek;
    private readonly Canvas lanes = new() { Background = Panels.Canvas, ClipToBounds = true };
    private readonly Border playhead = new() { Width = 2, Background = Brush.Parse("#4798E4"), IsHitTestVisible = false };
    private readonly StackPanel names = new();
    private readonly Border headers;
    private readonly List<MenuItem> linkItems = [];
    private readonly ScrollViewer scroll;
    internal readonly Canvas ruler = new() { ZIndex = 10, Height = RulerHeight, Background = Panels.Surface };
    internal readonly WaveLayer Waves;
    internal readonly ThumbnailLayer Thumbnails;
    private Rational rate;
    private ulong? current;
    private Captions? captions;
    internal event Action<Guid>? OpenCue;
    internal Canvas DropSurface => lanes;
    internal readonly Border EmptyDrop = new() { Background = Panels.Canvas, IsVisible = false };
    internal readonly CheckBox MatchSource = new() { IsChecked = true };

    /// <summary>Resolve the track under a timeline position.</summary>
    internal TimelineTrack? TrackAt(Point p)
    {
        int row = (int)Math.Floor((p.Y - RulerHeight) / RowHeight);
        if (p.Y < scroll.Offset.Y + RulerHeight || (uint)row >= trackRows.Count) return null;
        return snapshot.FirstOrDefault(t => t.Id == trackRows[row]);
    }

    /// <summary>Construct synchronized timeline headers, ruler and lanes.</summary>
    public TimelineView(ProjectDocument document, Action<long> seek, Button addVideo, Button addAudio, Button addCaptionTrack, Button split, Button addTitle)
    {
        Focusable = true;
        this.project = document;
        this.seek = seek;
        InitializeDrag();
        InitializeCueDrag();
        DetachedFromVisualTree += (_, _) => revalidateSources?.Stop();
        lanes.AddHandler(PointerPressedEvent, (_, _) => Focus(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { toolPicker, addVideo, addAudio, addCaptionTrack, split, magnet, ZoomButton("−", Labels.ZoomOut, .5), ZoomButton("+", Labels.ZoomIn, 2), scale }
        };
        // Keep text creation accessible even in a narrow detached timeline.
        // Scroll the other tools independently of the tracks and playhead.
        var overflow = new ScrollViewer
        {
            Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        overflow.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            double limit = overflow.Extent.Width - overflow.Viewport.Width;
            if (limit <= 0) return;
            double delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            overflow.Offset = new Vector(Math.Clamp(overflow.Offset.X - delta * 48, 0, limit), 0);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        addTitle.HorizontalAlignment = HorizontalAlignment.Stretch;
        addTitle.HorizontalContentAlignment = HorizontalAlignment.Center;
        addTitle.FontWeight = FontWeight.SemiBold;
        addTitle.Tag = "timeline-add-text";
        AutomationProperties.SetName(addTitle, Labels.AddTextClip);
        var tools = new Grid
        {
            ColumnDefinitions = new("Auto,*"), ColumnSpacing = 6,
            Children = { addTitle, overflow }
        };
        Grid.SetColumn(overflow, 1);
        SetDock(tools, Dock.Top);
        Children.Add(tools);
        headers = new Border
        {
            Width = 168, ClipToBounds = true, Background = Panels.Header,
            Child = new Canvas { Children = { names } }
        };
        SetDock(headers, Dock.Left);
        Children.Add(headers);
        lanes.VerticalAlignment = VerticalAlignment.Top;
        lanes.HorizontalAlignment = HorizontalAlignment.Left;
        scroll = new ScrollViewer
        {
            // Focusing a partially visible clip must not scroll the canvas under the pointer.
            BringIntoViewOnFocusChange = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top, Content = lanes
        };
        InitializeTools();
        Waves = new(scroll) { IsHitTestVisible = false };
        Thumbnails = new(document, scroll) { IsHitTestVisible = false };
        scroll.ScrollChanged += (_, _) =>
        {
            UpdateVerticalOffsets();
            Waves.Refresh();
            Thumbnails.Refresh();
        };
        scroll.SizeChanged += (_, _) => UpdateVerticalOffsets();
        scroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.OffsetProperty) UpdateVerticalOffsets();
        };
        scroll.AddHandler(PointerWheelChangedEvent, Scroll, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        BoxSelection.Attach(lanes, preview, () => current != null && drag == null && cueDrag == null, (area, modifiers, start) =>
        {
            if (area is { } box)
            {
                Focus();
                var cueHits = cueButtons.Where(pair => CueTargeted(pair.Value.Track) && !CueLocked(pair.Value.Track) &&
                    pair.Value.Button.TranslatePoint(default, lanes) is { } point &&
                    box.Intersects(new Rect(point, pair.Value.Button.Bounds.Size))).Select(pair => pair.Key);
                BoxSelection.Update(selectedCues, cueHits, modifiers);
                var ids = BoxSelection.Hits(lanes, clipButtons, box).ToArray();
                var unlocked = snapshot.Where(t => !t.Locked && targets.Contains(t.Id)).SelectMany(t => t.Blocks).Select(b => b.Id).ToHashSet();
                var hits = ids.Where(unlocked.Contains).ToArray();
                if (hits.Length > 0)
                {
                    try { hits = project.LinkedSelection(current!.Value, hits).Where(unlocked.Contains).ToArray(); }
                    catch (InvalidOperationException) { /* Locked partners cannot be moved. */ }
                }
                BoxSelection.Update(selectedClips, hits, modifiers);
                PrimaryClip = ids.Length == 1 ? ids[0] : null;
                Inspect?.Invoke(selectedCues.Count == 0 && selectedClips.Count == 1 ? selectedClips.First() : null);
                PaintSelection();
            }
            else
            {
                SelectClips(false);
                seek(FrameAt(start.X));
            }
        });
        Children.Add(new Grid { Children = { scroll, EmptyDrop } });
    }

    /// <summary>Keep track labels aligned with scrolled content.</summary>
    private void UpdateVerticalOffsets()
    {
        Canvas.SetTop(names, -scroll.Offset.Y);
        Canvas.SetTop(ruler, scroll.Offset.Y);
    }

    /// <summary>Create a zoom action for the toolbar.</summary>
    private Button ZoomButton(string text, string hint, double factor)
    {
        var button = new Button { Content = text, Width = 32, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(button, hint);
        ToolTip.SetTip(button, hint);
        button.Click += (_, _) => Zoom(factor);
        return button;
    }

    /// <summary>Change the time scale around the chosen anchor.</summary>
    internal void Zoom(double factor, double? pointer = null)
    {
        double before = pixelsPerSecond;
        pixelsPerSecond = Math.Clamp(before * factor, 3, 3072);
        double center = pointer ?? scroll.Viewport.Width / 2;
        double anchor = (scroll.Offset.X + center) / before;
        Load(loaded, snapshot, duration, captions);
        scroll.UpdateLayout();
        scroll.Offset = new Vector(Math.Max(0, anchor * pixelsPerSecond - center), scroll.Offset.Y);
    }

    /// <summary>Interpret platform wheel units and modifiers as a timeline action.</summary>
    internal static TimelineWheel ScrollDelta(Vector delta, PointerWheelPlatformDeltaUnit unit, KeyModifiers keys)
    {
        bool wheel = unit is PointerWheelPlatformDeltaUnit.Value120 or PointerWheelPlatformDeltaUnit.Detents
            or PointerWheelPlatformDeltaUnit.Lines;
        return TimelineWheel.Resolve(delta.X, delta.Y, wheel, keys.HasFlag(KeyModifiers.Control),
            keys.HasFlag(KeyModifiers.Alt), keys.HasFlag(KeyModifiers.Shift), keys.HasFlag(KeyModifiers.Meta));
    }

    /// <summary>Apply wheel navigation to the appropriate axis.</summary>
    private void Scroll(object? sender, PointerWheelEventArgs e)
    {
        if (drag != null) { e.Handled = true; return; }
        var d = ScrollDelta(e.Delta, e.PlatformDeltaInfo.Unit, e.KeyModifiers);
        if (d.Zoom != 0)
        {
            Zoom(Math.Pow(1.25, Math.Clamp(d.Zoom, -4, 4)), Math.Clamp(e.GetPosition(scroll).X, 0, scroll.Viewport.Width));
            e.Handled = true;
            return;
        }
        scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - d.X * 48, 0,
            Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width)), Math.Clamp(scroll.Offset.Y - d.Y * 48, 0,
            Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
        e.Handled = true;
    }

    /// <summary>Convert timeline time to a horizontal coordinate.</summary>
    private double X(Rational time) => time.Denominator <= 0 ? 0 : pixelsPerSecond * time.Numerator / time.Denominator;
    /// <summary>Map a horizontal coordinate back to a sequence frame.</summary>
    internal long FrameAt(double x) => (long)Math.Floor(Math.Max(0, x) * rate.Numerator / (pixelsPerSecond * rate.Denominator));
    /// <summary>Position the playhead at the requested frame.</summary>
    internal void MoveTo(long position)
    {
        frame = position;
        Canvas.SetLeft(playhead, frame * pixelsPerSecond * rate.Denominator / rate.Numerator);
    }
    /// <summary>Update ruler colors after a theme change.</summary>
    internal void RefreshRulerTheme()
    {
        EmptyDrop.Background = lanes.Background = Panels.Canvas;
        headers.Background = Panels.Header;
        ruler.Background = Panels.Surface;
        foreach (var child in names.Children)
        {
            if (child is TextBlock title)
            {
                title.Foreground = Panels.Text;
                continue;
            }
            if (child is not StackPanel row) continue;
            row.Background = Equals(row.Tag, SelectedTrack) ? Panels.Selection : Brushes.Transparent;
            foreach (var item in row.Children)
            {
                if (item is TextBlock text) text.Foreground = Panels.Text;
                else if (item is ToggleButton button) button.Foreground = Panels.Text;
            }
        }
        foreach (var tick in ruler.Children.OfType<TextBlock>().Where(t => t.Text?.StartsWith("│") == true))
            tick.Foreground = Panels.Muted;
    }

    internal double CanvasWidth => lanes.Width;
    internal double Head => Canvas.GetLeft(playhead);
    internal int BlockCount => lanes.Children.Count - 5;

    /// <summary>Distinguish audio lanes for track controls.</summary>
    internal bool IsAudioTrack(ulong id) => snapshot.Any(t => t.Id == id && t.Media == TrackMedia.Audio);

    /// <summary>Refresh lane switches from document state.</summary>
    internal void RefreshSwitches(IReadOnlyList<TimelineTrack> tracks)
    {
        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            if (snapshot[i].Muted == track.Muted && snapshot[i].Solo == track.Solo) continue;
            int row = trackRows.IndexOf(track.Id);
            if (row >= 0)
                names.Children[row + 1] = Header(track, (track.Media == TrackMedia.Audio ? "A" : "V") + (track.Index + 1));
        }
        snapshot = tracks;
    }

    private double renderedScale, renderedRowHeight;
    private (Rational Start, Rational End)? renderedArea;
    private IReadOnlyList<(Rational Time, string Label)> renderedMarkers = [];
    private Avalonia.Threading.DispatcherTimer? revalidateSources;

    // SDK snapshots allocate fresh lists for every edit. Compare the values that
    // drive clip geometry, labels, controls and source overlays, not list identity.
    /// <summary>Check whether existing rows can be reused.</summary>
    private bool SameRows(IReadOnlyList<TimelineTrack> tracks, Captions? next)
    {
        if (snapshot.Count != tracks.Count || (captions == null) != (next == null)) return false;
        for (int i = 0; i < tracks.Count; i++)
        {
            var a = snapshot[i];
            var b = tracks[i];
            if (a.Id != b.Id || a.Media != b.Media || a.Index != b.Index || a.Locked != b.Locked ||
                !a.Blocks.SequenceEqual(b.Blocks)) return false;
        }
        if (captions != null && next != null)
        {
            if (captions.Tracks.Count != next.Tracks.Count) return false;
            for (int i = 0; i < next.Tracks.Count; i++)
            {
                var a = captions.Tracks[i];
                var b = next.Tracks[i];
                if (a.Id != b.Id || a.Visible != b.Visible || a.Locked != b.Locked || !a.Cues.SequenceEqual(b.Cues)) return false;
            }
        }
        return true;
    }

    // A source may have been replaced in place without any change to its
    // path. Let the existing asynchronous caches check file stamps once after
    // a burst of edits. Keep valid images and waveforms visible in the meantime.
    /// <summary>Schedule media revalidation without duplicating timers.</summary>
    private void RevalidateSources()
    {
        if (revalidateSources == null)
        {
            var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            revalidateSources = timer;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Thumbnails.Refresh();
                Waves.Refresh();
            };
        }
        revalidateSources.Start();
    }

    /// <summary>Reconcile displayed tracks and clips with the selected sequence.</summary>
    public void Load(Sequence? sequence, IReadOnlyList<TimelineTrack> tracks, Rational length, Captions? captions = null)
    {
        CancelDrag();
        revalidateSources?.Stop();
        EmptyDrop.IsVisible = sequence == null && tracks.Count == 0;
        scroll.IsVisible = headers.IsVisible = !EmptyDrop.IsVisible;
        var area = sequence is { } activeArea ? project.WorkArea(activeArea.Id) : null;
        IReadOnlyList<(Rational Time, string Label)> markers =
            sequence is { } activeMarkers ? project.Markers(activeMarkers.Id) : [];
        if (renderedScale == pixelsPerSecond && renderedRowHeight == RowHeight &&
            loaded == sequence && duration.Equals(length) && renderedArea.Equals(area) &&
            renderedMarkers.SequenceEqual(markers) && SameRows(tracks, captions))
        {
            RefreshSwitches(tracks);
            this.captions = captions;
            // Link membership is not part of TimelineBlock.
            RefreshLinkMenu();
            RevalidateSources();
            return;
        }
        renderedScale = 0; // A failed partial rebuild cannot serve as a baseline.
        // Lane and header buttons are rebuilt. Keep keyboard ownership on
        // the persistent timeline without scrolling a clip into view.
        if (lanes.IsKeyboardFocusWithin || names.IsKeyboardFocusWithin) Focus();
        ResetTransitionButtons(sequence?.Id, tracks);
        clipButtons.Clear();
        cueButtons.Clear();
        if (current != sequence?.Id) selectedCues.Clear();
        linkItems.Clear();
        trackRows.Clear();
        if (current != sequence?.Id) selectedClips.Clear();
        this.captions = captions;
        if (current != sequence?.Id) { beforeFit = null; scroll.Offset = default; frame = 0; }
        duration = length;
        loaded = sequence;
        snapshot = tracks;
        excludedTargets = sequence is { } seq ? ExclusionsFor(seq.Id) : [];
        targets = TargetTracks(tracks, excludedTargets);
        if (!tracks.Any(t => t.Id == SelectedTrack)) SelectedTrack = null;
        scale.Text = $"{pixelsPerSecond:0} px/s";
        current = sequence?.Id;
        rate = sequence?.FrameRate ?? new Rational(30, 1);
        Waves.Reset(pixelsPerSecond);
        Thumbnails.Reset();
        lanes.Children.Clear();
        names.Children.Clear();
        ruler.Children.Clear();
        lanes.Children.Add(ruler);
        UpdateVerticalOffsets();
        names.Children.Add(new TextBlock { Text = sequence?.Name, Foreground = Panels.Text, Height = RulerHeight, Padding = new Thickness(8, 5),
            TextTrimming = TextTrimming.CharacterEllipsis, Width = 168 });
        double y = RulerHeight, end = X(length);
        // Create the control and interaction state for one clip.
        void AddClip(double x, double width, string label, string color, ulong? clipId = null, CaptionCue? cue = null, int layerIndex = -1)
        {
            end = Math.Max(end, x + width);
            var clip = new Button
            {
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                Background = Brush.Parse(color), Foreground = Brushes.White, Width = Math.Max(1, width - 1), Height = RowHeight - 2,
                MinWidth = 0, Padding = new Thickness(4, 2), ClipToBounds = true,
                HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top
            };
            clip.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(color switch
            {
                "#316F57" => "#1D503E", "#286553" => "#17483C", "#81569D" => "#5B3974", _ => "#383838"
            });
            AutomationProperties.SetName(clip, label);
            ToolTip.SetTip(clip, label);
            if (clipId is ulong id) WireMove(project, clip, id);
            if (cue != null) WireCue(clip, cue, layerIndex);
            else clip.Click += (_, _) => Inspect?.Invoke(clipId);
            Canvas.SetLeft(clip, x);
            Canvas.SetTop(clip, y + 1);
            lanes.Children.Add(clip);
        }
        foreach (var track in tracks.OrderBy(t => t.Media == TrackMedia.Subtitle ? -1 : (int)t.Media)
                     .ThenBy(t => t.Media == TrackMedia.Audio ? t.Index : -t.Index))
        {
            var (prefix, color) = track.Media switch
            {
                TrackMedia.Video => ("V", "#316F57"),
                TrackMedia.Audio => ("A", "#286553"),
                _ => ("S", "#81569D")
            };
            string name = prefix + (track.Index + 1);
            trackRows.Add(track.Id);
            names.Children.Add(Header(track, name));
            foreach (var block in track.Blocks)
            {
                if (block.Transition != null) continue;
                double x = X(block.Start), width = X(block.End) - x;
                if (width <= 0) continue;
                string label = block.IsAdjustment && block.Name is "" or "Adjustment Layer"
                    ? Labels.AdjustmentLayer
                    : string.IsNullOrEmpty(block.Name) ? $"{name} · {block.Id}" : block.Name;
                if (block.Audio is { } audio) Waves.Add(new(x, width, y, audio));
                if (block.Video is { } video) Thumbnails.Add(x, y, width, video);
                AddClip(x, width, label, !block.Enabled ? "#494949" : block.IsAdjustment ? "#714689" : color,
                    block.IsClip && track.Media != TrackMedia.Subtitle ? block.Id : null);
            }
            foreach (var block in track.Blocks.Where(b => b.Transition != null))
                DrawTransition(track, block, y);
            if (track.Media == TrackMedia.Subtitle && captions != null)
            {
                var layer = captions.Tracks[track.Index];
                double unit = pixelsPerSecond * rate.Denominator / rate.Numerator;
                foreach (var cue in layer.Cues)
                    AddClip(cue.Start * unit, (cue.End - cue.Start) * unit, cue.Text,
                        layer.Visible ? color : "#544A5B", cue: cue, layerIndex: track.Index);
            }
            y += RowHeight;
        }
        lanes.Width = ruler.Width = Math.Max(1800, end + 2 * pixelsPerSecond);
        lanes.Height = playhead.Height = Math.Max(y, 350);
        long step = Math.Max((long)Math.Ceiling(80 / pixelsPerSecond), (long)Math.Ceiling(lanes.Width / pixelsPerSecond / 500));
        for (int i = 0; i <= 500 && (double)i * step * pixelsPerSecond < lanes.Width; i++)
        {
            long second = checked(i * step);
            var tick = new TextBlock { Text = $"│ {second / 60:00}:{second % 60:00}", FontSize = 12, Foreground = Panels.Muted };
            Canvas.SetLeft(tick, second * pixelsPerSecond);
            Canvas.SetTop(tick, 8);
            ruler.Children.Add(tick);
        }
        if (sequence is { } active)
        {
            if (area is { } range)
            {
                var band = new Border { Height = 4, Width = Math.Max(1, X(range.End) - X(range.Start)),
                    Background = Panels.Accent, IsHitTestVisible = false };
                Canvas.SetLeft(band, X(range.Start));
                ruler.Children.Add(band);
            }
            foreach (var marker in markers)
            {
                var flag = new TextBlock { Text = "▼", FontSize = 11, Foreground = Brushes.Gold };
                ToolTip.SetTip(flag, marker.Label);
                AutomationProperties.SetName(flag, marker.Label);
                Canvas.SetLeft(flag, Math.Max(0, X(marker.Time) - 5));
                flag.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(flag).Properties.IsLeftButtonPressed) return;
                    seek(FrameTime.Count(marker.Time, active.FrameRate));
                    e.Handled = true;
                };
                ruler.Children.Add(flag);
            }
        }
        Waves.Width = lanes.Width;
        Waves.Height = lanes.Height;
        lanes.Children.Add(Waves);
        Thumbnails.Width = lanes.Width;
        Thumbnails.Height = lanes.Height;
        lanes.Children.Add(Thumbnails);
        Thumbnails.Refresh();
        Waves.Refresh();
        selectedCues.IntersectWith(cueButtons.Keys);
        selectedClips.IntersectWith(clipButtons.Keys);
        PaintSelection();
        preview.Width = lanes.Width;
        preview.Height = lanes.Height;
        lanes.Children.Add(preview);
        lanes.Children.Add(playhead);
        MoveTo(frame);
        RefreshRulerTheme();
        renderedScale = pixelsPerSecond;
        renderedRowHeight = RowHeight;
        renderedArea = area;
        renderedMarkers = markers;
    }
}
