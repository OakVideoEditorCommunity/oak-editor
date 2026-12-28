using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Oak.Application;

internal sealed partial class Workspace
{
    private EyedropperGesture? eyedropper;
    private CancellationTokenSource? eyedropperPreparation;

    private sealed class EyedropperGesture(Action<RgbaColor> preview, Action<bool> end)
    {
        internal Action<RgbaColor> Preview { get; } = preview;
        internal Action<bool> End { get; } = end;
    }

    /// <summary>Install workspace-level color sampling gestures.</summary>
    private void AttachEyedropperInput(Window window)
    {
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (pointPick != null && e.Key == Key.Escape)
            {
                EndPointPick();
                e.Handled = true;
                return;
            }
            if (eyedropper == null && eyedropperPreparation == null) return;
            e.Handled = true;
            if (e.Key == Key.Escape) EndEyedropper(false);
        }, RoutingStrategies.Tunnel);
        window.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (eyedropper is not { } gesture) return;
            e.Handled = true;
            if (TryEyedropperColor(e, out var color)) gesture.Preview(color);
        }, RoutingStrategies.Tunnel);
        window.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (pointPick is {} pick)
            {
                e.Handled = true;
                EndPointPick();
                if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed && sequenceViewer.TryViewerPoint(e,out var unit))
                    Try(() => pick(unit));
                return;
            }
            if (eyedropper is not { } gesture) return;
            e.Handled = true;
            if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed && TryEyedropperColor(e, out var color))
            {
                gesture.Preview(color);
                EndEyedropper(true);
            }
            else EndEyedropper(false);
        }, RoutingStrategies.Tunnel);
        window.Closed += (_, _) => EndEyedropper(false);
    }

    /// <summary>Activate the chosen viewer as the color source.</summary>
    private void BeginEyedropper(Func<bool> begin, Action<RgbaColor> preview, Action<bool> end)
    {
        if (eyedropper != null || eyedropperPreparation != null) return;
        // The preview ABI returns either sRGB or PQ BT.2020 regardless of
        // project export settings. Read the signal from the selected frame.
        var playing = transport.Active;
        transport.Stop();
        sequenceViewer.EndOverlay();
        var cancel = new CancellationTokenSource();
        eyedropperPreparation = cancel;
        _ = PrepareEyedropper(playing, begin, preview, end, cancel);
    }

    /// <summary>Prepare viewer pixels for an asynchronous sampling request.</summary>
    private async Task PrepareEyedropper(Viewer? playing, Func<bool> begin, Action<RgbaColor> preview,
        Action<bool> end, CancellationTokenSource cancel)
    {
        bool begun = false;
        try
        {
            if (playing != null) await playing.Pending.WaitAsync(cancel.Token);
            var viewers = new[] { sourceViewer, sequenceViewer };
            if (!viewers.Any(v => v.CanPrepareEyedropper))
                throw new InvalidOperationException(Labels.Translate("parameter.eyedropper_no_frame",
                    Labels.Chinese ? "请先在查看器中显示画面" : "Display a frame in a viewer first"));
            var preparations = viewers.Select(v => v.CanPrepareEyedropper
                ? v.PrepareEyedropper(cancel.Token) : Task.FromResult(true)).ToArray();
            await Task.WhenAll(preparations).WaitAsync(cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (windowClosed || eyedropperPreparation != cancel) return;
            bool source = sourceViewer.BeginEyedropper();
            bool sequence = sequenceViewer.BeginEyedropper();
            if (!source && !sequence)
                throw new InvalidOperationException(Labels.Translate("ui.WorkspaceEyedropper.frame_not_ready_please_retry", "Frame not ready. Please retry."));
            begun = begin();
            if (!begun) return;
            eyedropper = new(preview, end);
            status.Text = Labels.Translate("parameter.eyedropper_help",
                Labels.Chinese ? "在素材或序列查看器中取色，按 Esc 取消" : "Pick a pixel in the source or sequence viewer · Esc cancels");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!windowClosed && eyedropperPreparation == cancel) status.Text = ex.Message;
            if (begun) end(false);
        }
        finally
        {
            if (eyedropperPreparation == cancel)
            {
                eyedropperPreparation = null;
                if (eyedropper == null)
                {
                    sourceViewer.EndEyedropper();
                    sequenceViewer.EndEyedropper();
                }
            }
            cancel.Dispose();
        }
    }

    /// <summary>Read a color from the active sampling target.</summary>
    private bool TryEyedropperColor(PointerEventArgs e, out RgbaColor color) =>
        sourceViewer.TryEyedropperColor(e, out color) || sequenceViewer.TryEyedropperColor(e, out color);

    /// <summary>Finish sampling and restore workspace input.</summary>
    private void EndEyedropper(bool commit)
    {
        EndPointPick();
        var preparing = eyedropperPreparation;
        eyedropperPreparation = null;
        preparing?.Cancel();
        if (eyedropper is not { } gesture)
        {
            if (preparing == null) return;
            sourceViewer.EndEyedropper();
            sequenceViewer.EndEyedropper();
            status.Text = Labels.Cancelled;
            return;
        }
        eyedropper = null;
        sourceViewer.EndEyedropper();
        sequenceViewer.EndEyedropper();
        status.Text = commit ? "" : Labels.Cancelled;
        gesture.End(commit);
    }
}
