using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private readonly CheckBox cutAngle = new() { Content = Labels.CutAngle };
    private readonly WrapPanel angleButtons = new();
    private readonly TextBlock cameraHint = new() { Text = Labels.CameraHint, TextWrapping = TextWrapping.Wrap };
    private Viewer? mosaic;
    private bool camerasVisible;
    private CameraGrid? cameraGrid;
    private Multicam? displayedCamera;
    private CancellationTokenSource? cameraRequest;
    private Task cameraWork = Task.CompletedTask;
    private bool refreshCameras;

    /// <summary>Build the angle grid and camera controls.</summary>
    private Control BuildCameras()
    {
        mosaic = new Viewer(transport, Labels.Cameras, error => status.Text = error,
            gridClick: point => Try(() => SelectAngle(cameraGrid?.Hit(point.X, point.Y) ?? -1)));
        var footer = new StackPanel { Margin = new Thickness(5), Children = { cameraHint, angleButtons, cutAngle } };
        var scroll = new ScrollViewer { Content = footer, MaxHeight = 140 };
        DockPanel.SetDock(scroll, Dock.Bottom);
        return new DockPanel { Children = { scroll, mosaic } };
    }

    /// <summary>Create the camera group from selected footage after wizard confirmation.</summary>
    private async void CreateCameras()
    {
        var items = SelectedSources();
        if (items.Length < 2 || items.Any(item => item.Width <= 0))
        {
            var close = new Button { Content = Labels.Translate("ui.Cameras.ok", "OK"), IsDefault = true, IsCancel = true,
                HorizontalAlignment = HorizontalAlignment.Right };
            var dialog = new Oak.Views.CameraInfoView { DataContext = new Oak.Views.DialogHeading(Labels.CreateCameras) };
            dialog.Message2.Text = Labels.Translate("ui.Cameras.select_at_least_two_videos_in", "Select at least two videos in Project, without audio-only files");
            dialog.Fields.Children.Insert(1, close);
            close.Click += (_, _) => dialog.Close();
            dialog.Show(this);
            close.Focus();
            return;
        }
        var current = selected;
        var ids = items.Select(f => f.Id).ToArray();
        string name = current is { } seq ? $"{seq.Name} · {Labels.Cameras}" : Labels.Cameras;
        try
        {
            transport.Stop();
            if (await CameraWizard(items, name) is not { } result || windowClosed) return;
            ulong host = 0;
            Change(() => host = document.CreateMulticam(current, ids, result.Name, result.Offsets));
            if (current?.Id != host)
                Fill(document.Sequences.Single(sequence => sequence.Id == host));
            sequenceViewer.Seek(0);
            left.Select(2);
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    /// <summary>Resolve offsets using the selected synchronization method and cancellation token.</summary>
    private async Task<double[]> CameraOffsets(Footage[] items, int mode, CancellationToken cancel,
        IProgress<(int Index, bool Done)> progress)
    {
        if (mode == 0) return new double[items.Length];
        if (mode == 2)
        {
            var times = items.Select(item => document.SourceTimecode(item.Id) ??
                throw new InvalidOperationException(Labels.Translate("ui.Cameras.missing_source_timecode", "Missing source timecode") + " · " +
                    Path.GetFileName(item.Path))).ToArray();
            return Synchronization.CameraTimecodes(times);
        }
        foreach (var item in items)
            if (!item.HasAudio) throw new InvalidOperationException(Labels.Translate("ui.Cameras.missing_audio", "Missing audio") +
                " · " + Path.GetFileName(item.Path));
        var streams = items.Select(item => document.AudioStreamCount(item.Id)).ToArray();
        try { return await Task.Run(() => Synchronization.CameraAudio(items, cancel, streams, progress), cancel); }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException(Labels.Translate("ui.Cameras.no_reliable_audio_match", "No reliable audio match") + " · " + ex.Message);
        }
    }

    /// <summary>Map a sequence frame to exact rational time.</summary>
    private static Rational SequenceTime(Sequence sequence, long frame) =>
        new(checked(frame * sequence.FrameRate.Denominator), sequence.FrameRate.Numerator);

    /// <summary>Switch camera at the playhead with optional cutting for keyboard input.</summary>
    private void SelectAngle(int index, bool shortcut = false, bool noCut = false)
    {
        if (selected is not { } seq) return;
        // Rendering may lag audio. Take both values before Change stops playback.
        bool resume = transport.Active == sequenceViewer;
        long frame = resume ? transport.ClockFrame : sequenceViewer.Position;
        long sample = transport.ClockSample;
        var range = transport.PlaybackRange;
        var time = SequenceTime(seq, frame);
        var state = document.CameraAt(seq.Id, time);
        if (state == null || (uint)index >= state.Angles.Count || state.Current == index) return;
        bool fromSelection = shortcut && timeline.IsKeyboardFocusWithin && timeline.Selection().Contains(state.Clip);
        if (!fromSelection && !camerasVisible) return;
        if (!shortcut && state.Node != displayedCamera?.Node) return;
        Change(() => document.SwitchAngle(seq.Id, time, index, !noCut && (shortcut || cutAngle.IsChecked == true)));
        if (resume) sequenceViewer.ResumeAt(frame, sample, range);
    }

    /// <summary>Discard camera state when the source or sequence changes.</summary>
    private void ResetCameras()
    {
        refreshCameras = false;
        cameraRequest?.Cancel();
        cameraRequest = null;
        displayedCamera = null;
        cameraGrid = null;
        angleButtons.Children.Clear();
        cameraHint.IsVisible = true;
        mosaic?.Clear();
    }

    /// <summary>Coalesce requests to refresh the angle grid.</summary>
    private void ScheduleCameras()
    {
        if (!camerasVisible || selected == null) return;
        if (cameraRequest != null)
        {
            refreshCameras = true;
            return;
        }
        cameraRequest = new();
        cameraWork = UpdateCameras(cameraRequest);
    }

    /// <summary>Render the current angle set and discard superseded results.</summary>
    private async Task UpdateCameras(CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            do
            {
                refreshCameras = false;
                if (selected is not { } seq) return;
                var time = SequenceTime(seq, sequenceViewer.Position);
                var state = document.CameraAt(seq.Id, time);
                if (state == null) { ResetCameras(); return; }
                var grid = new CameraGrid(state.Rows, state.Columns, state.Angles.Count, seq.Width, seq.Height);
                var frames = new List<DisplayFrame>();
                foreach (var angle in state.Angles)
                {
                    frames.Add(await document.RenderAngleAsync(state, angle, time, grid, token));
                    token.ThrowIfCancellationRequested();
                }
                // A single surface needs one transfer. Only a mixed wall needs
                // another pass for its SDR angles, including empty angles.
                if (frames.Any(f => f.IsPq))
                    for (int i = 0; i < frames.Count; i++)
                        if (!frames[i].IsPq)
                            frames[i] = await document.RenderAngleAsync(state, state.Angles[i], time, grid, token, forcePq: true);
                token.ThrowIfCancellationRequested();
                if (refreshCameras && transport.Active != sequenceViewer) continue;
                mosaic!.ShowGrid(grid.Compose(frames, state.Current));
                cameraHint.IsVisible = false;
                cameraGrid = grid;
                if (displayedCamera?.Node != state.Node || displayedCamera.Current != state.Current)
                {
                    angleButtons.Children.Clear();
                    for (int i = 0; i < state.Angles.Count; i++)
                    {
                        int index = i;
                        var button = ActionButton($"{i + 1} · {state.Angles[i].Name}", () => SelectAngle(index));
                        ToolTip.SetTip(button, $"{i + 1} · {state.Angles[i].Name}");
                        if (i == state.Current) button.Background = Panels.Accent;
                        angleButtons.Children.Add(button);
                    }
                }
                displayedCamera = state;
            } while (refreshCameras);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                ResetCameras();
                status.Text = error.Message;
            }
        }
        finally
        {
            if (cameraRequest == request) cameraRequest = null;
            request.Dispose();
        }
    }
}
