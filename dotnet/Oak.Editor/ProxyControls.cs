using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Quercus;

internal sealed partial class Workspace
{
    private bool windowClosed;
    private CancellationTokenSource? proxyCancel;
    private ulong? proxySource;
    private readonly Dictionary<ulong, Button> proxyButtons = [];

    /// <summary>Build the proxy action for one source.</summary>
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
            else _ = EncodeProxy(id);
        });
        proxyButtons[id] = button;
        UpdateProxyButton(id, button);
        return button;
    }

    /// <summary>Reflect that source's encoding state in its button.</summary>
    private void UpdateProxyButton(ulong id, Button button)
    {
        var info = document.Proxy(id);
        bool ready = info.State == ProxyState.Ready;
        string label = proxySource == id ? Labels.CancelProxy : ready ?
            info.Enabled ? Labels.DisableProxy : Labels.EnableProxy : Labels.GenerateProxy;
        button.Content = label;
        ToolTip.SetTip(button, ready ? $"{label}\n{info.Path}" : label);
        button.IsEnabled = proxySource == id || ready ||
            (!pendingProxies.Contains(id) && info.CanGenerate);
    }

    /// <summary>Refresh controls after a proxy state change.</summary>
    private void UpdateProxyButtons()
    {
        cancelQueue.IsVisible = proxySource is ulong current && !proxyButtons.ContainsKey(current);
        foreach (var (id, button) in proxyButtons) UpdateProxyButton(id, button);
    }

    /// <summary>Reevaluate proxy use in the active view.</summary>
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

    private readonly Button cancelQueue = new() { IsVisible = false };
    private readonly Queue<ulong> proxyQueue = new();
    private readonly HashSet<ulong> pendingProxies = [];

    private string LinkProxyLabel => Local("链接已有代理…", "Link existing proxy…");

    private async Task ChooseProxy(ulong id)
    {
        var current = document;
        try
        {
            using var file = (await StorageProvider.OpenFilePickerAsync(new()
                { Title=LinkProxyLabel, AllowMultiple=false })).FirstOrDefault();
            if (file?.TryGetLocalPath() is not string path || current != document || windowClosed) return;
            SetProxyFile(id,path);
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void SetProxyFile(ulong id,string? path)
    {
        EnsureApplied();
        if (pendingProxies.Contains(id)) throw new InvalidOperationException(Labels.CancelProxy);
        document.LinkProxy(id,path);
        UpdateProxyButtons();
        ReloadProxy(id);
        status.Text = path == null ? Local("已解除代理链接", "Proxy unlinked") : Labels.ProxyReady;
    }

    private MenuItem ProxyMenu(Func<ulong[]> targets)
    {
        var menu = new MenuItem { Header = Labels.Translate("avalonia.ProxyMedia", "Proxy media") };
        menu.Items.Add(new MenuItem { IsEnabled = false });
        menu.SubmenuOpened += (_, e) =>
        {
            if (e.Source != menu) return;
            menu.Items.Clear();
            var ids = document.ProxyTargets(targets());
            var ready = new Dictionary<ulong, ProxyStatus>();
            var missing = new List<ulong>();
            foreach (var id in ids)
            {
                var info = document.Proxy(id);
                if (info.State == ProxyState.Ready) ready[id] = info;
                else if (info.CanGenerate && !pendingProxies.Contains(id)) missing.Add(id);
            }
            void Add(string title, int count, Action action)
            {
                var item = Item(count > 1 ? $"{title} ({count})" : title, action);
                item.IsEnabled = count > 0;
                menu.Items.Add(item);
            }
            Add(Labels.GenerateProxy, missing.Count, () => _ = QueueProxies(missing));
            if (ids.Length == 1 && !pendingProxies.Contains(ids[0]))
            {
                var id = ids[0];
                menu.Items.Add(Item(LinkProxyLabel, () => _ = ChooseProxy(id)));
                if (document.Proxy(id).Path.Length > 0)
                    menu.Items.Add(Item(Local("解除代理链接", "Unlink proxy"), () => SetProxyFile(id,null)));
            }
            if (proxyCancel != null) Add(Labels.CancelProxy, pendingProxies.Count, () => proxyCancel?.Cancel());
            foreach (bool enable in new[] { true, false })
                Add(enable ? Labels.EnableProxy : Labels.DisableProxy, ready.Values.Count(s => s.Enabled != enable),
                    () => SetProxies(enable, ready.Keys.ToHashSet()));

            // Every transcode has a separate directory. Let the user pick one
            // instead of launching a file manager window per clip.
            string reveal = Labels.Translate("avalonia.ProxyFolder", "Open proxy folder");
            void Open(string path) => System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true });
            if (ready.Count <= 1) Add(reveal, ready.Count, () => Open(ready.Values.Single().Path));
            else
            {
                var folders = new MenuItem { Header = reveal };
                foreach (var source in binSources.Where(s => ready.ContainsKey(s.Id)))
                    folders.Items.Add(Item(Path.GetFileName(source.Path), () => Open(ready[source.Id].Path)));
                menu.Items.Add(folders);
            }
            var delete = Labels.Translate("timeline.context.delete_proxy", "Delete proxy");
            var cached = ready.Where(pair => Path.GetFileName(Path.GetDirectoryName(pair.Value.Path)) == "proxy" &&
                Guid.TryParseExact(new FileInfo(pair.Value.Path).Directory?.Parent?.Name,"N",out Guid _))
                .Select(pair => pair.Key).ToArray();
            Add(delete, cached.Length, () =>
            {
                EnsureApplied();
                try { document.DeleteProxies(cached, document.CacheDirectory(() => preferences.CacheDirectory)); }
                finally { UpdateProxyButtons(); ReloadProxy(sourceViewer.Id ?? 0); }
            });
        };
        return menu;
    }

    /// <summary>Queue the selected footage for proxy encoding.</summary>
    private Task EncodeProxy(ulong id) => QueueProxies([id]);

    // New imports append to the active queue. Only one encoder can own the
    // session at a time, and cancellation drops all remaining work.
    private async Task QueueProxies(IEnumerable<ulong> ids)
    {
        foreach (var id in ids)
            if (pendingProxies.Add(id)) proxyQueue.Enqueue(id);
        if (proxyCancel != null || proxyQueue.Count == 0) return;
        using var cancel = new CancellationTokenSource();
        proxyCancel = cancel;
        string? failure = null;
        int completed = 0;
        try
        {
            var defaults = preferences;
            EditorSession.ConfigureProxies(defaults.Width, defaults.Height, defaults.Divider, defaults.Crf, defaults.Audio);
            var cache = document.CacheDirectory(() => defaults.CacheDirectory);
            while (!windowClosed && proxyQueue.TryDequeue(out var id))
            {
                if (importing != null) await importing.Task;
                cancel.Token.ThrowIfCancellationRequested();
                try
                {
                    var info = document.Proxy(id);
                    if (!info.CanGenerate || info.State == ProxyState.Ready) continue;
                    proxySource = id;
                    cancelQueue.Content = $"{Labels.CancelProxy}   {completed + 1}/{completed + pendingProxies.Count}";
                    var job = document.GenerateProxyAsync(id, cache, cancel.Token);
                    UpdateProxyButtons();
                    await job;
                    if (importing != null) await importing.Task;
                    if (windowClosed) return;
                    if (!defaults.EnableGenerated && document.Proxy(id).Enabled) document.EnableProxy(id, false);
                }
                catch (Exception error) when (error is not OperationCanceledException) { failure = error.Message; }
                finally
                {
                    pendingProxies.Remove(id);
                    completed++;
                    proxySource = null;
                    if (!windowClosed) document.ObserveProxy();
                }
            }
            if (!windowClosed) status.Text = failure ?? Labels.ProxyReady;
        }
        catch (OperationCanceledException) { if (!windowClosed) status.Text = Labels.ProxyCancelled; }
        catch (Exception error) { if (!windowClosed) status.Text = error.Message; }
        finally
        {
            proxyQueue.Clear();
            pendingProxies.Clear();
            proxyCancel = null;
            if (!windowClosed) Try(() =>
            {
                cancelQueue.IsVisible = false;
                UpdateProxyButtons();
                ReloadProxy(sourceViewer.Id ?? 0);
            });
        }
    }
}
