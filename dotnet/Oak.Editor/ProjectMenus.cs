using Avalonia.Controls;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private readonly RecentProjects? recent = App.Smoke ? null : new(OakPaths.Current.State);
    private readonly MenuItem recentMenu = new() { Header = Labels.Translate("menu.file.open_recent", "Open recent") };

    /// <summary>Rebuild recent project commands from saved entries.</summary>
    private void PopulateRecent()
    {
        recentMenu.Items.Clear();
        foreach (var path in recent?.Read() ?? [])
        {
            var entry = Item(path, () => OpenRecent(path));
            ToolTip.SetTip(entry, path);
            recentMenu.Items.Add(entry);
        }
        recentMenu.IsEnabled = recentMenu.Items.Count > 0;
        recentMenu.Items.Add(new Separator());
        recentMenu.Items.Add(BindCommand("clearopenrecent", Item(Labels.Translate("menu.file.clear_recent", "Clear recent"), () =>
        {
            recent?.Clear();
            PopulateRecent();
        })));
    }

    /// <summary>Update recent history after opening a project.</summary>
    private void RememberProject(string path)
    {
        try { recent?.Remember(path); PopulateRecent(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Console.Error.WriteLine(ex.Message); }
    }

    /// <summary>Resolve and open a stored project reference.</summary>
    private void OpenRecent(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(path);
        if (document == null) { if (!picking) opening = OpenLocalProject(path); return; }
        // Give each open project its own undo history and native resources.
        var start = ProjectEditorProcess();
        start.ArgumentList.Add("--open-ove");
        start.ArgumentList.Add(path);
        launchProject(start, null);
    }

    private MenuItem? proxyPreview;

    /// <summary>Switch preview use of proxy media.</summary>
    private void ToggleProxyPreview()
    {
        var next = preferences with { UseProxyMedia = !preferences.UseProxyMedia };
        try
        {
            if (!App.Smoke) next.Save(SettingsFile);
            ApplyPreviewDefaults(next);
        }
        finally { if (proxyPreview != null) proxyPreview.IsChecked = preferences.UseProxyMedia; }
    }

    /// <summary>Apply saved preview policy to the viewers.</summary>
    private void ApplyPreviewDefaults(EditorPreferences next)
    {
        bool changed = next.UseProxyMedia != preferences.UseProxyMedia;
        bool resolutionChanged = next.PreviewDivisor != preferences.PreviewDivisor;
        bool cacheChanged = next.CacheRoot != preferences.CacheRoot;
        if (changed) EditorSession.UseProxyMedia(next.UseProxyMedia);
        preferences = App.Defaults = next;
        if (proxyPreview != null) proxyPreview.IsChecked = next.UseProxyMedia;
        if (document == null) return;
        if (resolutionChanged)
        {
            sourceViewer.ResetResolution();
            sequenceViewer.ResetResolution();
        }
        if (!changed)
        {
            if (cacheChanged) ClearCache();
            return;
        }

        ReloadProxy(sourceViewer.Id ?? 0);
    }

    /// <summary>Change proxy use for eligible sources.</summary>
    private void ToggleProxies()
    {
        if (proxyCancel != null) throw new InvalidOperationException(Labels.CancelProxy);
        var ready = document.Sources.Where(s => document.Proxy(s.Id).State == ProxyState.Ready).ToArray();
        if (ready.Length == 0) { Preferences(true); return; }
        SetProxies(ready.Any(s => !document.Proxy(s.Id).Enabled));
    }

    private void SetProxies(bool enable, IReadOnlySet<ulong>? targets = null)
    {
        EnsureApplied();
        // UseProxies already records a grouped edit. Rebuilding the entire
        // workspace would unload the active viewer and stop its audio.
        document.UseProxies(enable, targets);
        undoItem.IsEnabled = undo.IsEnabled = CanUndo;
        redoItem.IsEnabled = redo.IsEnabled = CanRedo;
        UpdateHistory();
        UpdateProxyButtons();
        ReloadProxy(sourceViewer.Id ?? 0);
    }

    /// <summary>Begin caption entry from a menu command.</summary>
    private void StartCaption()
    {
        EnsureCueApplied();
        CloseCue();
        if (document.ReadCaptions(ActiveSequence.Id).Tracks.Count == 0) AddCaptionTrack();
        right.Select(2);
        captionTiming.Playhead.IsChecked = true;
        captionText.Focus();
    }
}
