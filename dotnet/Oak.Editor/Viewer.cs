using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

using Oak.Application;
using Quercus;

internal sealed partial class Viewer : DockPanel
{
    private const int W = PreviewSurface.Width, H = PreviewSurface.Height;

    private readonly TextBlock output = new() { FontSize = 11, Foreground = Brushes.Silver,
        VerticalAlignment = VerticalAlignment.Center };
    internal int PreviewDepth { get; private set; }
    internal string? PreviewSignal => output.Text;
    private readonly TextBlock counter = TimeLabel(Labels.CurrentTime, Brush.Parse("#E9B02A"));
    private readonly TextBlock duration = TimeLabel(Labels.Duration, Brushes.LightGray);
    private readonly Button first, previous, next, final, play;
    private readonly Avalonia.Controls.Shapes.Rectangle pauseGlyph = new()
    {
        Width = 9, Height = 9,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly List<Button> transportButtons = [];
    private readonly Slider seek = new() { Minimum = 0, Maximum = 0, IsEnabled = false, Focusable = false, Height = 22 };
    private bool seekUpdating;

    /// <summary>Keep transport time readouts in a consistent font and color.</summary>
    private static TextBlock TimeLabel(string name, IBrush brush)
    {
        var text = new TextBlock { FontFamily = new FontFamily("Noto Sans Mono"), FontSize = 12,
            Foreground = brush, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(text, name);
        ToolTip.SetTip(text, name);
        return text;
    }
    private readonly PreviewTransport transport;
    private bool hasAudio, hasVideo;
    private readonly ScopeView scope = new() { Background = Brushes.Black };
    private readonly ComboBox views = new() { ItemsSource = Labels.Views, SelectedIndex = 0 };
    private readonly ComboBox zoom = new() { ItemsSource = new[] { Labels.Translate("viewer.context.zoom_fit", "Fit"), "1:1" }, SelectedIndex = 0 };
    internal int ScopeSamples => scope.Samples;
    /// <summary>Switch the preview mode through the same selection path as the viewer controls.</summary>
    internal void SelectView(int mode) => views.SelectedIndex = mode;
    private long totalSamples;
    private readonly Action<string> report;
    private CancellationTokenSource? request;
    private sealed record Picture(long Tag, DisplayFrame Frame)
    {
        // A one-way Vulkan ownership transfer cannot be replayed into a
        // second VkDevice when a detached viewer creates a new surface.
        internal object? Consumer;
    }
    private Picture? image;
    internal bool NeedsCpuPreview => image?.Frame.External != null || (sharedPreview && !Pending.IsCompleted);
    private bool sharedPreview = OperatingSystem.IsLinux() && !WindowBackend.SdrOnly && Environment.GetEnvironmentVariable("OAK_VK_PREVIEW") != "0";
    private long retrySharedAt;
    private readonly object imageLock = new();

    /// <summary>Swap the displayed picture under the image lock and close a displaced external image unless
    /// it is reused.</summary>
    private void Publish(Picture? next)
    {
        lock (imageLock)
        {
            var old = Interlocked.Exchange(ref image, next);
            if (old?.Frame.External != next?.Frame.External) old?.Frame.External?.Dispose();
        }
    }
    private long tag;
    private ProjectDocument? document;
    private Rational rate;
    private long position, last;
    private int width, height, inputWidth, inputHeight;
    private readonly bool fixedGrid;
    private readonly Viewbox fit;
    private readonly ScrollViewer native;
    private double displayScale = 1;
    internal int PreviewSamples => width * height;

    /// <summary>Read the current display scale for pixel-to-layout conversion.</summary>
    private double RenderScale()
    {
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        return double.IsFinite(scaling) && scaling > 0 ? scaling : 1;
    }

    /// <summary>Recompute the presentation plane after a scale or raster change.</summary>
    private void UpdatePlaneGeometry()
    {
        displayScale = RenderScale();
        if (fixedGrid) (plane.Width, plane.Height) = (W, H);
        else if (zoom.SelectedIndex == 0 && inputWidth > 0 && inputHeight > 0)
            (plane.Width, plane.Height) = (inputWidth, inputHeight);
        else (plane.Width, plane.Height) = PreviewSurface.LogicalSize(
            width > 0 ? width : W, height > 0 ? height : H, displayScale);
    }

    /// <summary>Detach the plane before reparenting it between fit and native-size containers.</summary>
    private void SetZoom()
    {
        fit.Child = null;
        native.Content = null;
        if (zoom.SelectedIndex == 1)
        {
            native.Content = plane;
            native.Offset = default;
        }
        else fit.Child = plane;
        fit.IsVisible = zoom.SelectedIndex != 1;
        native.IsVisible = zoom.SelectedIndex == 1;
        UpdatePlaneGeometry();
        plane.RequestFrame();
    }
    public ulong? Id { get; private set; }
    public Task Pending { get; private set; } = Task.CompletedTask;
    private Picture? shown;
    private long presented;
    internal long PresentedTag => Volatile.Read(ref presented);
    internal long RequestedTag => tag;
    internal bool Presented => Displayed && Volatile.Read(ref presented) == tag;
    /// <summary>Ask the presentation backend for a video frame callback.</summary>
    internal void RequestFeedback() => plane.RequestVideoFrame();
    internal event Action<long>? PositionChanged;
    internal long Position => position;
    public bool Displayed => image?.Tag == tag && ReferenceEquals(image, Volatile.Read(ref shown));

    /// <summary>Connect a viewer’s presentation surface and transport controls to the shared playback
    /// clock.</summary>
    public Viewer(PreviewTransport transport, string label, Action<string> report, bool scopes = false, Action<Point>? gridClick = null)
    {
        // Keep the viewing surround neutral across workspace themes.
        Background = Brush.Parse("#242424");
        this.transport = transport;
        this.report = report;
        fixedGrid = gridClick != null;
        play = TransportButton("▶", Labels.Play, TogglePlay);
        pauseGlyph.Bind(Avalonia.Controls.Shapes.Shape.FillProperty,
            play.GetObservable(Button.ForegroundProperty));
        Avalonia.Automation.AutomationProperties.SetName(this, label);
        plane = CreatePlane();
        if (WindowBackend.SdrOnly) output.Text = "SDR";
        UpdatePlaneGeometry();
        plane.IsVisible = false;
        plane.Failed += error =>
        {
            Clear();
            report(error.Message);
        };
        first = TransportButton("|◀", Labels.First, () => Seek(0));
        previous = TransportButton("◀◀", Labels.Previous, () => Seek(position - 1));
        next = TransportButton("▶▶", Labels.Next, () => Seek(position + 1));
        final = TransportButton("▶|", Labels.Last, () => Seek(last));
        transportButtons.AddRange([first, previous, play, next, final]);
        ApplyTheme();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { first, previous, play, next, final }
        };
        var controls = new Grid { ColumnDefinitions = new("*,Auto,*"), Height = 34, Margin = new Thickness(6, 0) };
        string seekHint = Labels.Translate("viewer.context.playback_position", "Playback position");
        Avalonia.Automation.AutomationProperties.SetName(seek, seekHint);
        ToolTip.SetTip(seek, seekHint);
        seek.Margin = new Thickness(8, 2, 8, 0);
        seek.ValueChanged += (_, args) =>
        {
            if (!seekUpdating) Seek((long)Math.Round(args.NewValue));
        };
        Grid.SetColumn(buttons, 1);
        controls.Children.Add(buttons);
        ToolTip.SetTip(output, Labels.PreviewSignal);
        var times = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { counter, output } };
        if (!fixedGrid)
        {
            diagnosticHint.Click += (_, _) => ShowDiagnostics();
            times.Children.Add(diagnosticHint);
        }
        if (scopes) times.Children.Add(fpsDisplay);
        var left = new Viewbox { Child = times, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { duration } };
        string zoomHint = Labels.Translate("avalonia.PreviewZoom", Labels.Chinese ? "预览缩放" : "Preview zoom");
        ToolTip.SetTip(zoom, zoomHint);
        Avalonia.Automation.AutomationProperties.SetName(zoom, zoomHint);
        right.Children.Add(zoom);
        zoom.SelectionChanged += (_, _) => SetZoom();
        var end = new Viewbox { Child = right, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(end, 2);
        controls.Children.Add(left);
        controls.Children.Add(end);
        if (scopes)
        {
            ToolTip.SetTip(views, Labels.Scopes);
            Avalonia.Automation.AutomationProperties.SetName(views, Labels.Scopes);
            views.SelectionChanged += (_, _) =>
            {
                if (views.SelectedIndex < 0) return;
                scope.IsVisible = views.SelectedIndex != 0;
                plane.IsVisible = false;
                scope.Reset();
                Request(position);
            };
            right.Children.Add(views);
        }
        var transportArea = new StackPanel { Orientation = Orientation.Vertical, Children = { seek, controls } };
        SetDock(transportArea, Dock.Bottom);
        if (gridClick == null) Children.Add(transportArea);
        fit = new Viewbox { Stretch = Stretch.Uniform, Child = plane };
        native = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsVisible = false
        };
        // Paint only the surround. Neither fit nor native zoom may inset
        // the video plane: a border would change its pixel mapping.
        var screen = new Border
        {
            Background = fixedGrid ? Brushes.Black : Brush.Parse("#333333"),
            Child = new Grid { Children = { fit, native, scope } }
        };
        if (!fixedGrid)
        {
            screen.ContextMenu = ResolutionMenu(scopes);
            screen.LayoutUpdated += (_, _) =>
            {
                if (zoom.SelectedIndex == 1 && RenderScale() != displayScale) UpdatePlaneGeometry();
            };
        }
        if (gridClick != null)
        {
            screen.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            screen.PointerPressed += (_, e) =>
            {
                if (!plane.IsVisible || !e.GetCurrentPoint(screen).Properties.IsLeftButtonPressed) return;
                gridClick(e.GetPosition(plane));
                e.Handled = true;
            };
        }
        else
        {
            Focusable = true;
            screen.PointerPressed += (_, e) =>
            {
                if (!EditingOverlay && e.GetCurrentPoint(screen).Properties.IsLeftButtonPressed) Focus();
            };
        }
        if (scopes) AttachOverlayInput(screen);
        Children.Add(screen);
    }

    /// <summary>Refresh transport colors while preserving the primary playback action.</summary>
    internal void ApplyTheme()
    {
        foreach (var button in transportButtons)
        {
            bool primary = ReferenceEquals(button, play);
            var background = primary ? Panels.Primary : Panels.Control;
            var foreground = primary ? Panels.PrimaryText : Panels.ControlText;
            button.Background = background;
            button.Foreground = foreground;
            button.Resources["ButtonBackground"] = background;
            button.Resources["ButtonBackgroundPointerOver"] = primary ? Panels.PrimaryHover : Panels.ControlHover;
            button.Resources["ButtonBackgroundPressed"] = primary ? Panels.PrimaryPressed : Panels.ControlPressed;
            button.Resources["ButtonBackgroundDisabled"] = primary ? Panels.Primary : Panels.ControlDisabled;
            button.Resources["ButtonForeground"] = foreground;
            button.Resources["ButtonForegroundPointerOver"] = foreground;
            button.Resources["ButtonForegroundPressed"] = foreground;
            button.Resources["ButtonForegroundDisabled"] = primary ? Panels.PrimaryText : Panels.ControlDisabledText;
            button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
            button.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
            button.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
            button.Resources["ButtonBorderBrushDisabled"] = Brushes.Transparent;
        }
    }

    /// <summary>Center the multicam composite in the fixed grid and assign it a new presentation
    /// tag.</summary>
    internal void ShowGrid(DisplayFrame grid)
    {
        Publish(new Picture(++tag, PreviewSurface.Center(grid)));
        plane.IsVisible = true;
        plane.RequestFrame();
    }

    /// <summary>Bind the displayed transport symbol to a descriptive hint and click action.</summary>
    private static Button TransportButton(string label, string hint, Action action)
    {
        var button = new Button
        {
            Content = label, Width = 26, Height = 23, MinHeight = 0, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("DejaVu Sans"), FontSize = 12, IsEnabled = false
        };
        Avalonia.Automation.AutomationProperties.SetName(button, hint);
        ToolTip.SetTip(button, hint);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Retire preview work, overlays and transport ownership before releasing the current
    /// source.</summary>
    public void Clear()
    {
        DiscardUpcoming();
        EndEyedropper();
        EndOverlay();
        transport.Stop(this);
        scope.Reset();
        ResetPresentationFps();
        play.IsEnabled = false;
        request?.Cancel();
        DropRegion();
        ClearPlaybackBuffers();
        Volatile.Write(ref presented, 0);
        request = null;
        sourceRange = null;
        Id = null;
        ResetDiagnostics();
        document = null;
        proxySize = null;
        first.IsEnabled = previous.IsEnabled = next.IsEnabled = final.IsEnabled = plane.IsVisible = false;
        duration.Text = counter.Text = "";
        seekUpdating = true;
        seek.Maximum = seek.Value = 0;
        seek.IsEnabled = false;
        seekUpdating = false;
        Publish(null);
    }

    /// <summary>Bind the source dimensions, rate and duration and prepare the initial viewer
    /// position.</summary>
    public void Load(ProjectDocument project, ulong id, int w, int h, Rational fps, Rational length, bool audio, (int, int)? proxy = null)
    {
        long initial = id == Id ? position : 0;
        // Hiding a Wayland child destroys its presenter and Vulkan device.
        // Keep the last picture visible until the replacement arrives for
        // this same viewer. A different source still clears immediately.
        if (ReferenceEquals(document, project) && Id == id && hasVideo &&
            w > 0 && h > 0 && fps.Numerator > 0 && fps.Denominator > 0)
        {
            transport.Stop(this);
            DiscardUpcoming();
            EndEyedropper();
            EndOverlay();
            request?.Cancel();
            DropRegion();
            sourceRange = null;
            ResetPresentationFps();
        }
        else Clear();
        hasAudio = audio;
        hasVideo = w > 0 && h > 0;
        if ((!hasVideo && !audio) || fps.Numerator <= 0 || fps.Denominator <= 0) return;
        totalSamples = FrameTime.Count(length, new(48000, 1));
        play.IsEnabled = totalSamples > 0;
        if (!hasVideo) w = h = 1;
        (inputWidth, inputHeight) = (w, h);
        proxySize = proxy;
        ConfigureRaster();
        rate = fps;
        document = project;
        Id = id;
        long frames = FrameTime.Count(length, rate);
        duration.Text = Timecode.Format(frames, rate);
        last = Math.Max(0, frames - 1);
        Seek(initial);
    }

    /// <summary>Stop playback only if this viewer owns the transport.</summary>
    internal void Pause() => transport.Stop(this);

    /// <summary>Stop the shared transport and request a new frame with a fresh FPS baseline.</summary>
    public void Seek(long frame)
    {
        ResetPresentationFps();
        transport.Stop();
        ResetDiagnostics();
        Request(frame);
    }

    /// <summary>Invalidate lookahead and timing samples whenever the viewer enters or leaves
    /// playback.</summary>
    internal void Playing(bool active)
    {
        ResetPresentationFps();
        DiscardUpcoming();
        DiagnosticsPlaying(active);
        if (active) EndOverlay();
        else if (document != null && (image?.Frame.External != null || sharedPreview && request != null))
        {
            // Active is already clear. Restart even a first in-flight request:
            // the position may be ahead of both the published and shown frame.
            Redraw();
        }
        play.Content = active ? pauseGlyph : "▶";
        string hint = active ? Labels.Pause : Labels.Play;
        ToolTip.SetTip(play, hint);
        Avalonia.Automation.AutomationProperties.SetName(play, hint);
    }

    /// <summary>Expose the same buttons to menu actions so enabled state stays consistent.</summary>
    internal IEnumerable<(string Label, Button Control)> TransportCommands() =>
        [(Labels.Play + " / " + Labels.Pause, play), (Labels.First, first), (Labels.Previous, previous),
            (Labels.Next, next), (Labels.Last, final)];

    /// <summary>Route keyboard playback through the button’s click handler.</summary>
    internal void ClickPlay() => play.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private (long First, long End)? sourceRange;

    /// <summary>Convert marks only for the matching source, limiting the result to the available target
    /// frames.</summary>
    internal (long Offset, long Length)? SourceSelection(ulong source, Rational target, long sourceLength) =>
        source == Id && sourceRange is { } r ? FrameTime.SourceRange(r.First, r.End, rate, target, sourceLength) : null;

    /// <summary>Edit the source marks using an exclusive end even when the last displayed frame is
    /// selected.</summary>
    internal void MarkSource(bool? first, bool reset = false)
    {
        if (!play.IsEnabled) return;
        var (start, end) = sourceRange ?? (0, last + 1);
        sourceRange = first switch
        {
            true when reset => (0, end),
            false when reset => (start, last + 1),
            true => (position, Math.Max(position + 1, end)),
            false => (start > position ? 0 : start, position + 1),
            null => null
        };
        duration.Text = sourceRange is { } r
            ? $"{Timecode.Format(r.First, rate)} – {Timecode.Format(r.End - 1, rate)}"
            : Timecode.Format(last + 1, rate);
    }

    /// <summary>Play or navigate the marked source interval when one exists.</summary>
    internal void SourceRangeCommand(Key key)
    {
        if (sourceRange is { } range)
        {
            if (key == Key.Space) PlayRange(range.First, range.End);
            else Seek(key == Key.I ? range.First : range.End - 1);
        }
        else if (key == Key.Space) TransportKey(Key.L);
    }

    /// <summary>Consume transport keys only when this viewer can play.</summary>
    internal bool TransportKey(Key key)
    {
        if (!play.IsEnabled) return false;
        switch (key)
        {
            case Key.J:
            case Key.Left: Seek(position - 1); break;
            case Key.K: Pause(); break;
            case Key.L: if (transport.Active != this) TogglePlay(); break;
            case Key.Space: TogglePlay(); break;
            case Key.Right: Seek(position + 1); break;
            case Key.Home: Seek(0); break;
            case Key.End: Seek(last); break;
            default: return false;
        }
        return true;
    }

    /// <summary>Toggle ownership of the shared clock for the loaded document.</summary>
    private void TogglePlay()
    {
        if (document == null || Id is not ulong id || !play.IsEnabled) return;
        if (transport.Active == this) { transport.Stop(); return; }
        if (position == last) Seek(0);
        transport.Start(this, document, id, position, rate, totalSamples, hasAudio, report);
    }

    internal bool LoopPlayback { get; set; }

    /// <summary>Start a bounded playback pass whose end is the first excluded frame.</summary>
    internal void PlayRange(long firstFrame, long exclusiveEnd)
    {
        if (document == null || Id is not ulong id || !play.IsEnabled) return;
        if (firstFrame < 0 || firstFrame > last || firstFrame >= exclusiveEnd)
            throw new ArgumentOutOfRangeException(nameof(firstFrame));
        long end = Math.Min(totalSamples, FrameTime.FirstSample(exclusiveEnd, rate));
        Seek(firstFrame);
        transport.Start(this, document, id, firstFrame, rate, end, hasAudio, report, loopFrame: firstFrame);
    }

    /// <summary>Resume at a precise audio sample while retaining the displayed video frame and optional
    /// bounds.</summary>
    internal void ResumeAt(long frame, long sample, PreviewTransport.Bounds? range = null)
    {
        if (document == null || Id is not ulong id || !play.IsEnabled) return;
        if (position != frame) Seek(frame);
        transport.Start(this, document, id, position, rate, Math.Min(totalSamples, range?.EndSample ?? totalSamples),
            hasAudio, report, sample, range?.LoopFrame ?? 0);
    }

    /// <summary>Skip overdue intermediate requests while the previous render is still
    /// outstanding.</summary>
    internal void Tick(long frame)
    {
        SamplePresentationFps();
        if (Math.Clamp(frame, 0, last) != position && Pending.IsCompleted) Request(frame);
    }

    // Replacing the image at the current time must not seek, reset the
    // insertion boundary, reschedule timeline edits or stop the audio clock.
    /// <summary>Invalidate the current picture even when a live parameter edit has not advanced the
    /// document revision.</summary>
    internal void Redraw()
    {
        // An in-progress grading gesture can change the rendered image
        // several times before the journal advances to a new revision.
        DiscardUpcoming();
        Request(position, notify: false);
    }

    /// <summary>Supersede the previous render and give the new position a distinct presentation
    /// tag.</summary>
    private void Request(long frame, bool notify = true)
    {
        if (document == null || Id is not ulong id) return;
        EndOverlay();
        request?.Cancel();
        tag++;
        position = Math.Clamp(frame, 0, last);
        if (notify) PositionChanged?.Invoke(position);
        counter.Text = Timecode.Format(position, rate);
        first.IsEnabled = previous.IsEnabled = position > 0;
        final.IsEnabled = next.IsEnabled = position < last;
        seekUpdating = true;
        seek.Maximum = last;
        seek.Value = position;
        seek.IsEnabled = play.IsEnabled;
        seekUpdating = false;
        if (!hasVideo) return;
        request = new();
        Pending = DrawAsync(document, id, request);
    }

    // Only presenters that can track all readers opt into buffer reuse.
    /// <summary>Let the platform offer a reusable CPU destination for playback.</summary>
    partial void RentPlaybackBuffer(ref float[]? buffer);
    /// <summary>Return an unused CPU destination to the platform pool.</summary>
    partial void ReturnPlaybackBuffer(float[] buffer);
    /// <summary>Retire platform buffers after the raster or source changes.</summary>
    partial void ClearPlaybackBuffers();
    /// <summary>Allow the backend to retain the current playback storage for reuse.</summary>
    partial void RememberPlaybackBuffer(DisplayFrame frame);

    /// <summary>Choose cached, shared or CPU rendering and publish only a current result. Retire unclaimed
    /// buffers on every exit.</summary>
    private async Task DrawAsync(ProjectDocument project, ulong id, CancellationTokenSource cancel)
    {
        float[]? buffer = null;
        VulkanImage? pendingImage = null;
        try
        {
            // Finish the editor command and project queries before the worker takes the project lock.
            if (EditorSession.OpenFxEnabled) await Task.Yield();
            cancel.Token.ThrowIfCancellationRequested();
            var time = new Rational(checked(position * rate.Denominator), rate.Numerator);
            bool reuse = transport.Active == this && !HasCachedFrame(project, id, position);
            bool share = reuse && sharedPreview && Environment.TickCount64 >= retrySharedAt && views.SelectedIndex == 0;
            if (!share) DiscardUpcoming();
            if (reuse && !share) RentPlaybackBuffer(ref buffer);
            var frame = share ? await PlaybackFrame(project, id, time, cancel.Token)
                              : await Preview(project, id, time, cancel.Token, buffer);
            // Until Publish takes ownership, every early return must release the native
            // image through finally. A cancelled render can still deliver a valid handle.
            pendingImage = frame.External;
            if (share && pendingImage == null)
            {
                // Avoid allocating a fresh fallback frame for every tick.
                retrySharedAt = Environment.TickCount64 + 2000;
                Console.Error.WriteLine("GPU display export unavailable. Using buffered playback.");
            }
            cancel.Token.ThrowIfCancellationRequested();
            if (views.SelectedIndex > 0)
            {
                if (pendingImage != null) return;
                var data = await Task.Run(() => new VideoScopes(frame), cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                scope.Show(data, views.SelectedIndex);
                return;
            }
            Publish(new Picture(tag, pendingImage != null ? frame : PreviewSurface.Exact(frame, width, height)));
            pendingImage = null;
            if (reuse && buffer == null) RememberPlaybackBuffer(frame);
            plane.IsVisible = true;
            plane.RequestFrame();
            if (share && frame.External != null) QueueUpcoming(project, id);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!cancel.IsCancellationRequested)
            {
                scope.Reset();
                Publish(null);
                transport.Stop(this);
                counter.Text = "—";
                plane.IsVisible = false;
                report(error is OperationCanceledException ? Labels.Cancelled : error.Message);
            }
        }
        finally
        {
            pendingImage?.Dispose();
            if (buffer != null && document == project) ReturnPlaybackBuffer(buffer);
            if (request == cancel) request = null;
            cancel.Dispose();
        }
    }

}
