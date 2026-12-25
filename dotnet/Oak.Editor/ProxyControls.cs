using Avalonia.Controls;
using Quercus;

internal sealed partial class Workspace
{
    private bool windowClosed;
    private CancellationTokenSource? proxyCancel;
    private ulong? proxySource;
    private readonly Dictionary<ulong, Button> proxyButtons = [];

    private Button ProxyButton(ulong id)
    {
        var button = ActionButton("", () =>
        {
            if (proxySource == id) { proxyCancel?.Cancel(); return; }
            var info = document.Proxy(id);
            if (info.State == ProxyState.Ready)
            {
                document.EnableProxy(id, !info.Enabled);
                UpdateProxyButtons();
                ReloadProxy(id);
            }
            else if (proxyCancel == null) _ = EncodeProxy(id);
        });
        proxyButtons[id] = button;
        UpdateProxyButton(id, button);
        return button;
    }

    private void UpdateProxyButton(ulong id, Button button)
    {
        var info = document.Proxy(id);
        bool ready = info.State == ProxyState.Ready;
        string label = proxySource == id ? Labels.CancelProxy : ready ?
            info.Enabled ? Labels.DisableProxy : Labels.EnableProxy : Labels.GenerateProxy;
        button.Content = label;
        ToolTip.SetTip(button, ready ? $"{label}\n{info.Path}" : label);
        button.IsEnabled = proxySource == id || ready ||
            (proxyCancel == null && info.CanGenerate);
    }

    private void UpdateProxyButtons()
    {
        foreach (var (id, button) in proxyButtons) UpdateProxyButton(id, button);
    }

    private void ReloadProxy(ulong id)
    {
        timeline.Thumbnails.ClearImages();
        timeline.Thumbnails.Refresh();
        ClearCache();
        if (sourceViewer.Id == id) sourceViewer.ChangeProxy(SourceProxy(id));
        if (sequenceViewer.Id != null && selected is Sequence seq)
            sequenceViewer.ChangeProxy(SequenceProxy(seq, document.Tracks(seq.Id)));
        ResetCameras();
        if (camerasVisible) ScheduleCameras();
    }

    private async Task EncodeProxy(ulong id)
    {
        using var cancel = new CancellationTokenSource();
        proxyCancel = cancel;
        proxySource = id;
        try
        {
            var defaults = preferences;
            EditorSession.ConfigureProxies(defaults.Width, defaults.Height, defaults.Divider, defaults.Crf, defaults.Audio);
            var job = document.GenerateProxyAsync(id, document.CacheDirectory(() => defaults.CacheDirectory), cancel.Token);
            UpdateProxyButtons();
            await job;
            if (!windowClosed)
            {
                if (!defaults.EnableGenerated && document.Proxy(id).Enabled) document.EnableProxy(id, false);
                status.Text = Labels.ProxyReady;
            }
        }
        catch (OperationCanceledException) { if (!windowClosed) status.Text = Labels.ProxyCancelled; }
        catch (Exception error) { if (!windowClosed) status.Text = error.Message; }
        finally
        {
            proxySource = null;
            proxyCancel = null;
            if (!windowClosed) Try(() =>
            {
                document.ObserveProxy();
                UpdateProxyButtons();
                ReloadProxy(id);
            });
        }
    }
}
