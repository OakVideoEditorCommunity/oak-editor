using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

using Oak.Application;
using Quercus;

internal sealed class App : Avalonia.Application
{
    private static bool? recovery;
    private static Workspace? workspace;

    /// <summary>Record startup progress for plug-in diagnostics.</summary>
    private static void Stage(string step)
    {
        if (UseOpenFxWorker || NoOpenFx || recovery.HasValue)
            Console.WriteLine($"Startup pid={Environment.ProcessId} step={step} elapsed={startup.ElapsedMilliseconds}ms");
    }
    private static readonly System.Diagnostics.Stopwatch startup = System.Diagnostics.Stopwatch.StartNew();
    private static string? readManifest;
    private static string? openFxWarning;
    internal static bool CanRetryOpenFx => openFxWarning != null && !NoOpenFx && !EditorSession.OpenFxEnabled;
    private static bool editExtension;
    internal static bool Smoke { get; private set; }
    internal static EditorPreferences Defaults = new();
    internal static bool SdrPreview { get; private set; }
    internal static bool NoOpenFx { get; private set; }

    internal static bool UseOpenFxWorker { get; private set; }

    /// <summary>Configure plug-in hosting for this launch.</summary>
    internal static int EnablePlugins()
    {
        if (!EditorSession.BindOpenFxDialogs())
            Console.Error.WriteLine("OFX dialog dispatcher is bound to another thread");
        return UseOpenFxWorker
            ? EditorSession.EnableOpenFx(Path.Combine(AppContext.BaseDirectory,
                OperatingSystem.IsWindows() ? "quercus-worker.exe" : "quercus-worker"))
            : EditorSession.EnableOpenFxInProcess();
    }

    // Native descriptor callbacks can abort or hang before managed exception
    // handling runs. Probe the same installation in a disposable process
    // before letting the editor construct its own in-process descriptors.
    private const int ProbeSuccess = 42;
    internal static int? ProbeFailureCode { get; private set; }
    /// <summary>Check recovery state before initializing OpenFX.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string,int> ProbeResults = new();
    internal static void CheckOpenFxStartup(string? only = null)
    {
        var start = Workspace.EditorProcess();
        start.ArgumentList.Add("--probe-ofx");
        start.RedirectStandardInput = true;
        start.RedirectStandardError = true;
        start.Environment["QUERCUS_OFX_PROBE"] = "1";
        if (only != null) start.Environment["QUERCUS_OFX_PROBE_ONLY"] = only;
        else start.Environment.Remove("QUERCUS_OFX_PROBE_ONLY");
        using var child = System.Diagnostics.Process.Start(start) ?? throw new IOException("OpenFX probe");
        Stage($"preflight pid={child.Id}");
        child.StandardInput.Close();
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        child.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) { drained.TrySetResult(); return; }
            if (!e.Data.StartsWith("OAK_OFX_", StringComparison.Ordinal)) { Console.Error.WriteLine(e.Data); return; }
            if (e.Data.Length > 32768) return;
            var parts = e.Data.Split(' ');
            int count = -1;
            if (parts is not ["OAK_OFX_BEGIN", _] &&
                !(parts is ["OAK_OFX_END", _, _] && int.TryParse(parts[1],out count) && count >= 0)) return;
            try
            {
                var path = System.Text.Encoding.UTF8.GetString(Convert.FromHexString(parts[^1]));
                if (Path.IsPathFullyQualified(path) && (only == null || only == path))
                    ProbeResults[path] = count;
            }
            catch (FormatException) { }
        };
        child.BeginErrorReadLine();
        bool timeout = !child.WaitForExit(15000);
        if (timeout)
        {
            try { child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (child.HasExited) { }
        }
        drained.Task.Wait(500);
        if (timeout) throw new TimeoutException("OpenFX discovery timed out");
        if (child.ExitCode != ProbeSuccess)
        {
            if (only == null) ProbeFailureCode = child.ExitCode;
            throw new IOException($"OpenFX discovery failed ({child.ExitCode})");
        }
    }

    private static int RunPluginHelper(bool probe)
    {
        int result;
        try
        {
            EditorSession.EnableOpenFxInProcess();
            result = probe ? ProbeSuccess : Workspace.LibraryWorker();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            result = 1;
        }
        // All project streams and transactions have left their using scopes.
        // On Linux, dlclose and normal exit both run third-party destructors
        // while plugin threads may still be running (Beauty Box 6). Only these
        // disposable helpers can let the kernel reclaim the whole host at once.
        if (OperatingSystem.IsLinux())
        {
            Console.Out.Flush();
            Console.Error.Flush();
            HelperExit.Immediate(result);
        }
        EngineLifetime.Shutdown();
        return result;
    }

    private static class HelperExit
    {
        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")]
        internal static extern void Immediate(int status);
    }

    /// <summary>Start the desktop lifetime with the requested recovery options.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        int previousPid = 0;
        if (args is ["--startup-monitor", "inline" or "worker", var pid] && int.TryParse(pid, out previousPid))
        {
            if (!Console.IsInputRedirected || !StartupStatus.Interrupted(Console.In)) return 0;
            recovery = args[1] == "worker";
            args = ["--safe-mode"];
        }
        if (StartupStatus.Monitor(args)) StartupMonitor.Arm(args.Contains("--ofx-worker"));
        // The library worker and automation protocols own their standard streams.
        if (!args.Contains("--smoke") && args is not ["--probe-ofx"] and not ["--library-add", ..] and not ["--sqlite-location"])
            DesktopLog.Start(args.Any(a => a is "--no-ofx" or "--safe-mode" or "--ofx-worker"), recovery.HasValue);
#if OAK_DESKTOP
        if (args is ["--smoke", "surface"])
            return new WindowBackend().Configure(AppBuilder.Configure<SurfaceSmoke>()).StartWithClassicDesktopLifetime(args);
#endif
        if (args is ["--probe-ofx"] && Console.IsInputRedirected)
            return RunPluginHelper(probe: true);
        var openFx = OpenFxStartup.Disabled;
        try
        {
            if (args is ["--library-add"] or ["--library-add", "--ofx"] && Console.IsInputRedirected)
                return args.Length == 1 ? Workspace.LibraryWorker() : RunPluginHelper(probe: false);
            if (args is ["--sqlite-location"])
            {
                if (EditorSession.ConfiguredLibrary(out bool useDefault) is { } path && Path.IsPathFullyQualified(path))
                    Console.Write((useDefault ? "D" : "C") + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(path)));
                return 0;
            }
            var options = EditorOptions.Parse(args);
            SdrPreview = options.SdrPreview;
            UseOpenFxWorker = options.UseOpenFxWorker;
            NoOpenFx = options.OpenFx == OpenFxStartup.Disabled &&
                (options.Remaining is not ["--smoke", _] || args.Contains("--no-ofx") || args.Contains("--safe-mode"));
            readManifest = options.ReadManifest;
            editExtension = options.AllowEdits;
            openFx = options.OpenFx;
            args = options.Remaining;
        }
        catch (IOException) when (args is ["--sqlite-location"]) { return 1; }
        catch (ArgumentException ex)
        {
            // A rejected command line is a controlled exit, not a startup crash.
            StartupMonitor.Ready();
            Console.Error.WriteLine(ex.Message);
            return 64;
        }
        Stage(recovery.HasValue ? $"interrupted previousPid={previousPid} worker={recovery.Value}" :
            NoOpenFx ? "safe (OpenFX disabled)" : "external OpenFX worker");
        var backend = new WindowBackend();
        int result;
        bool stopped;
        try
        {
            if (openFx != OpenFxStartup.Disabled)
            {
                try
                {
                    if (openFx == OpenFxStartup.Automatic)
                    {
                        Stage("plugin preflight");
                        CheckOpenFxStartup();
                        Stage("preflight passed");
                    }
                    Stage("register plugins");
                    int count = EnablePlugins();
                    Console.WriteLine($"OpenFX registered {count} plugin types ({(UseOpenFxWorker ? "worker" : "in-process")})");
                }
                catch (Exception error) when (openFx == OpenFxStartup.Automatic)
                {
                    openFxWarning = $"OpenFX startup failed: {error.Message}";
                    Console.Error.WriteLine(openFxWarning);
                }
            }
            Stage("initialize UI");
            result = backend.Configure(AppBuilder.Configure<App>())
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception error) when (backend.DisplayUnavailable(error))
        {
            Console.Error.WriteLine("Oak requires a Wayland display. Sign in to a Wayland session and start Oak again.");
            result = 1;
        }
        finally
        {
            bool clientsStopped = false;
            try
            {
                // The desktop loop has stopped. Never tear down native state
                // while a device call on the audio owner is still in progress.
                clientsStopped = workspace == null || workspace.StopClients() && workspace.AudioDrained();
            }
            finally
            {
                workspace = null;
                backend.Stop();
                stopped = clientsStopped && (recovery.HasValue || EngineLifetime.Shutdown());
            }
        }
        StartupMonitor.Ready(); // graceful exit before an async startup action completes
        if (stopped) return result;
        Console.Error.WriteLine("Editor clients or shared GPU did not shut down cleanly");
        return result == 0 ? 1 : result;
    }

    /// <summary>Set the new workspace as the desktop main window.</summary>
    internal static void Adopt(Workspace next, IClassicDesktopStyleApplicationLifetime desktop)
    {
        workspace = next;
        desktop.MainWindow = next;
    }

    /// <summary>Initialize application resources.</summary>
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        var theme = new FluentTheme { DensityStyle = DensityStyle.Compact };
        theme.Palettes.Add(ThemeVariant.Dark, new ColorPaletteResources { Accent = Avalonia.Media.Color.Parse("#316F57") });
        theme.Palettes.Add(ThemeVariant.Light, new ColorPaletteResources { Accent = Avalonia.Media.Color.Parse("#286553") });
        Styles.Add(theme);
        MenuSpacing.Install(Styles);
        if (OperatingSystem.IsWindows())
        {
            using var image = typeof(App).Assembly.GetManifestResourceStream("Oak.Manager.Icon")!;
            Styles.Add(new Style(x => x.Is<Window>())
            {
                Setters = { new Setter(Window.IconProperty, new WindowIcon(image)) }
            });
        }
        Styles.Add(new Style(x => x.Is<TemplatedControl>())
        {
            Setters = { new Setter(TemplatedControl.FontSizeProperty, 12d) }
        });
    }

    /// <summary>Create the initial window once the desktop lifetime is available.</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }
        if (recovery is bool failedWorker)
        {
            // Keep recovery independent of installed language packs and plugin settings.
            Labels.Packs = new LanguagePacks([], Workspace.ReadDefaults().Language);
            desktop.MainWindow = new StartupRecoveryWindow(failedWorker, OakPaths.Current.Logs, StartupMonitor.Restart);
            desktop.MainWindow.Opened += (_, _) => Stage("recovery dialog visible");
            base.OnFrameworkInitializationCompleted();
            return;
        }
        bool smoke = desktop.Args is ["--smoke", _];
        Smoke = smoke;
        if (!smoke)
        {
            foreach (var failure in OakPaths.Current.Migrate()) Console.Error.WriteLine(failure);
            Defaults = Workspace.ReadDefaults();
            // Swapchain format is fixed at surface creation. Keep all panels
            // on one startup policy even after a preference change.
            SdrPreview |= Defaults.DisplayBits == 8;
            EditorSession.UseProxyMedia(Defaults.UseProxyMedia);
            RequestedThemeVariant = Defaults.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        }
        Labels.Packs = new LanguagePacks(smoke ? [] : LanguagePacks.Directories(), Defaults.Language);
        var window = new Workspace { ExtensionManifest = readManifest, AllowEdits = editExtension };
        workspace = window;
        desktop.MainWindow = window;
        if (desktop.Args is not ["--smoke", _])
            window.Opened += async (_, _) =>
            {
                Stage($"open workspace language={Labels.Packs.Active} sdr={SdrPreview} proxy={Defaults.UseProxyMedia}");
                if (Defaults.NeedsSetup && desktop.Args is not ["--library-stdin", "--new-project"])
                    await window.StartupSetup();
                if (!window.IsVisible) return;
                await window.StartProject(desktop.Args);
                Stage("workspace ready");
                StartupMonitor.Ready();
                if (openFxWarning is { } warning) window.ShowOpenFxWarning(warning);
                await window.CheckAtStartup();
            };
        if (desktop.Args is ["--smoke", var media])
            window.Opened += (_, _) => DispatcherTimer.RunOnce(async () =>
            {
                try
                {
                    if (media == "welcome")
                    {
                        WindowBackend.CheckSdr();
                        if ((NoOpenFx || UseOpenFxWorker) && (window.Title != Labels.WindowTitle || window.Title == "Oak"))
                            throw new InvalidOperationException("Missing troubleshooting mode title");
                        if (OperatingSystem.IsWindows() && window.Icon is null)
                            throw new InvalidOperationException("Missing Oak title bar icon");
                        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
                        window.VerifyLanguageMenu();
                        window.Close();
                    }
                    else if (media == "effects") await window.VerifyEffectsHost();
                    else if (media == "about") window.VerifyAbout();
                    else if (media == "uhd") await window.VerifyUhd();
                    else if (media == "multitrack") await window.VerifyMultitrackPlayback();
                    else if (media == "stills") await window.VerifyStillTimeline();
                    else if (media == "cameras") await window.VerifyCameras();
                    else if (media == "captions") await window.VerifyCaptions();
                    else if (media == "tracks") await window.VerifyTracks();
                    else if (media == "bin-proxies") await window.VerifyBinProxies();
                    else if (media == "assistant") await window.VerifyAssistant();
                    else if (media == "extension") await window.VerifyExtension();
                    else if (media == "exchange") await window.VerifyExchange();
                    else if (media == "export") await window.VerifyExport();
                    else if (media is "ofx" or "ofx-auto") await window.VerifyOpenFx();
                    else if (media == "input") await window.VerifyInput();
                    else if (media == "recover") window.VerifyRecovery();
                    else if (media == "postgres") await window.VerifyRemoteLibrary();
                    else if (media == "library") await window.VerifyLibrary();
                    else if (media is "library-live" or "library-close")
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                        await window.VerifyLiveLibrary(media == "library-close");
                    }
                    else await window.Verify(media);
                }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); return; }
                Console.WriteLine("OAK_EDITOR_OK");
                desktop.Shutdown();
            }, TimeSpan.FromMilliseconds(600));
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed partial class Workspace : Oak.Views.Shell
{
    // Desktop smoke tests must not read or write the user's recovery journal,
    // remembered database, project leases or library backups.
    private static string WorkspaceState => App.Smoke &&
        Environment.GetEnvironmentVariable("OAK_SMOKE_STATE") is { } state && Path.IsPathFullyQualified(state)
            ? state : OakPaths.Current.State;

    private readonly string recovery = Path.Combine(WorkspaceState, "recovery");
    private readonly TextBlock status;
    private readonly PreviewTransport transport = new();
    private readonly Viewer sourceViewer, sequenceViewer;

    private readonly TextBox title = new() { Text = Labels.SequenceName, MinWidth = 180 };
    private readonly TextBox width = new() { Text = "1920", Width = 86 };
    private readonly TextBox height = new() { Text = "1080", Width = 86 };
    private readonly TextBox numerator = new() { Text = "30", Width = 90 };
    private readonly TextBox denominator = new() { Text = "1", Width = 80 };
    private readonly ComboBox resolutionPreset = new()
    {
        ItemsSource = PropertyDetails.ResolutionPresets(), SelectedIndex = PropertyDetails.ResolutionIndex(1920, 1080),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly ComboBox frameRatePreset = new()
    {
        ItemsSource = PropertyDetails.FrameRatePresets(), SelectedIndex = PropertyDetails.FrameRateIndex(new Rational(30, 1)),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly PropertyDetails sequenceInformation = new();
    private bool updatingSequenceFields;
    private readonly CheckBox interlaced = new() { Content = Labels.Interlaced };
    private double pluginDuration;
    private readonly Button cancelPlugin;
    private OpenFxRender? shownRender;
    private readonly DispatcherTimer pluginTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Button undo, redo, apply;
    private readonly Menu menu;
    private readonly MenuItem undoItem, redoItem;
    private ProjectDocument document = null!;
    private ulong? selection;
    private bool timelineClosed;
    /// <summary>Detach the active sequence from the workspace.</summary>
    private void CloseSequence()
    {
        if (selected == null) return;
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        timelineClosed = true;
        Fill(null);
        DrawBrowser();
    }

    private Sequence? selected;
    private long selectionRevision;
    private bool picking;
    private readonly ProjectHubPanel projects = new();
    private LibrarySnapshot? library;
    private CancellationTokenSource? copying
    {
        get;
        set
        {
            field = value;
            CancelTransfer.IsVisible = value != null;
        }
    }

    /// <summary>Construct the editing surface and connect its commands.</summary>
    public Workspace()
    {
        status = Status;
        InstallActivity();
        CancelTransfer.Content = Local("取消", "Cancel") + " (Esc)";
        CancelTransfer.Click += (_, _) => copying?.Cancel();
        LeaseWarning.Text = Local("工程库写入已中断。后续编辑仅保存在本机，请另存副本。", "Library writes stopped. Further edits stay local. Save a separate copy.");
        SaveDetached.Content = Local("另存副本…", "Save a copy…");
        SaveDetached.Click += (_,_) => Pick(Operation.Save);
        menu = Commands;
        shellBody = Body;
        compositor = Compositor;
        pageStrip = Pages;
        var operations = Operations;
        AttachShortcuts(this);
        if (!App.Smoke && File.Exists(ShortcutPath))
        {
            try { SetShortcuts(Shortcuts.Load(ShortcutPath)); }
            catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); }
        }
        revertItem = Item(Labels.Translate("menu.file.revert", "Revert"), () => SwitchProject(true), "F12");
        chooseFile = ChooseFile;
        Title = Labels.WindowTitle;
        sourceViewer = new Viewer(transport, Labels.Source, error => status.Text = error);
        sequenceViewer = new Viewer(transport, Labels.Timeline, error => status.Text = error, scopes: true);
        undo = ActionButton(Labels.Undo, () => HistoryStep(false), "Ctrl+Z");
        redo = ActionButton(Labels.Redo, () => HistoryStep(true), "Ctrl+Shift+Z");
        apply = ActionButton(Labels.Apply, Apply);
        undoItem = Item(Labels.Undo, () => HistoryStep(false), "Ctrl+Z");
        redoItem = Item(Labels.Redo, () => HistoryStep(true), "Ctrl+Shift+Z");
        UpdateMenu();
        cancelPlugin = ActionButton(Labels.CancelPlugin, () =>
        {
            // Saving can retire this frame before the next progress tick. Consume
            // the click even then, without forwarding it to a newer render.
            cancelPlugin!.IsEnabled = false;
            shownRender?.Cancel();
        });
        cancelPlugin.IsVisible = false;
        DockPanel.SetDock(cancelPlugin, Dock.Bottom);
        operations.Children.Insert(0, cancelPlugin);
        stopExtensionButton = ActionButton(Labels.StopExtension, StopExtension);
        stopExtensionButton.IsVisible = false;
        DockPanel.SetDock(stopExtensionButton, Dock.Bottom);
        operations.Children.Insert(0, stopExtensionButton);
        exportPanel.Content = exportRows;
        DockPanel.SetDock(exportPanel, Dock.Bottom);
        operations.Children.Insert(0, exportPanel);
        ConfigurePages();
        BuildProjectHub();
        shellBody.Children.Add(ManagerLayout());
        RefreshRecoveries();
        timer.Tick += (_, _) => Try(() =>
        {
            if (HasWriterLease)
            {
                Heartbeat();
                if (!picking && !switching && !sequenceViewer.DraggingOverlay && pendingCommit is not { IsCompleted: false })
                    _ = SaveLive(automatic: true);
                return;
            }
            if (document != null && !switching && !picking && !sequenceViewer.DraggingOverlay &&
                !document.EditingGesture)
                SaveLocal(periodic:true);
        });
        Closing += (_, e) =>
        {
            EndEyedropper(false);
            if (exports.Count > 0) { e.Cancel = true; ShowExportQueue(); status.Text = Labels.ExportBusy; return; }
            if (HasWriterLease && proxyCancel != null) { status.Text = Labels.CancelProxy; e.Cancel = true; return; }
            if (extensionToken != null) EndExtensionEdit(false);
            if (picking) { copying?.Cancel(); e.Cancel = true; return; }
            if (document == null) return;
            try
            {
                EnsureApplied();
                sequenceViewer.EndOverlay();
                transport.Stop();
                scenePreview?.Deactivate();
                if (effectsView?.Model.Playing == true) effectsView.Model.Playing = false;
                if ((EditorSession.OpenFxEnabled && document.PreviewPending) || effectsView?.PreviewPending == true || scenePreview?.PreviewPending == true)
                {
                    e.Cancel = true;
                    CloseAfterPreview();
                    return;
                }
                if (HasWriterLease && document.Dirty)
                {
                    e.Cancel = true;
                    CloseAfterLibrarySave();
                    return;
                }
                if (!HasWriterLease) SaveLocal();
                document.Flush();
                if (effectsPanels.Length > 0) DockState(effectsPanels[0].SaveGroups, false, "effects");
                right.SwitchWorkspace(3, right);
                DockState(left.SaveGroups, false);
            }
            catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); e.Cancel = true; }
        };
        Closed += (_, _) => StopClients();
    }

    /// <summary>Display recovery information about plug-in startup.</summary>
    internal void ShowOpenFxWarning(string warning)
    {
        string message = $"{warning} Use \"{Labels.TrustPlugins}\" to retry.";
        if (Labels.Chinese)
            message = App.ProbeFailureCode is int code
                ? $"OpenFX 插件探测进程异常退出（{code}）。可用「{Labels.TrustPlugins}」重试。"
                : $"OpenFX 启动失败，可用「{Labels.TrustPlugins}」重试。";
        ReportActivity(message, Notice.Warning);
    }

    /// <summary>Drain preview work during shutdown.</summary>
    private async Task DrainPreview()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!windowClosed && (document.PreviewPending || effectsView?.PreviewPending == true || scenePreview?.PreviewPending == true))
        {
            OpenFxRender.Active?.Cancel();
            await Task.Delay(40, timeout.Token);
        }
    }

    /// <summary>Resume window closure after preview teardown.</summary>
    private async void CloseAfterPreview()
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try { await DrainPreview(); }
        catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); return; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
        if (!windowClosed) Close();
    }

    // Also called if the desktop loop unwinds before Closed is delivered.
    private readonly ClientShutdown shutdown = new();

    /// <summary>Check whether audio work has finished.</summary>
    internal bool AudioDrained()
    {
        try { return transport.Drained.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException error) { Console.Error.WriteLine(error.Message); return false; }
    }

    /// <summary>Stop clients that can still issue document requests.</summary>
    internal bool StopClients()
    {
        foreach (var job in exports.Values.ToArray()) job.Cancel();
        caching?.Cancel();
        updateLifetime.Cancel();
        CancelAssistantForReset();
        pluginTimer.Stop();
        windowClosed = true;
        scenePreview?.Dispose();
        effectsView?.Dispose();
        camerasVisible = false;
        return shutdown.Stop(StopExtension, stopReader.Dispose, () => proxyCancel?.Cancel(), timer.Stop,
            StopBrowser, () => timeline?.Thumbnails.Stop(), () => timeline?.Waves.Stop(),
            ResetCameras, transport.Dispose, sourceViewer.Clear, sequenceViewer.Clear,
            ReleaseLibrary, DetachLibrary, () => targetLibrary?.Dispose(), () => document?.Dispose());
    }

    /// <summary>Report UI command failures in the status area.</summary>
    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); }
    }

    /// <summary>Create a button for a synchronous workspace command.</summary>
    private Button ActionButton(string label, Action action, string? shortcut = null)
    {
        var button = new Button { Content = label };
        Avalonia.Automation.AutomationProperties.SetName(button, shortcut ?? label);
        if (shortcut != null) ToolTip.SetTip(button, shortcut);
        button.Click += (_, _) => Try(action);
        return button;
    }

    /// <summary>Attach a menu action to the workspace error handler.</summary>
    private MenuItem Item(string caption, Action action, string? shortcut = null)
    {
        return ConfigureItem(new MenuItem(), caption, action, shortcut);
    }

    private MenuItem ConfigureItem(MenuItem item, string caption, Action action, string? shortcut = null)
    {
        item.Header = caption;
        if (shortcut != null)
        {
            var gesture = KeyGesture.Parse(shortcut);
            item.InputGesture = DisplayGesture(gesture);
            menuKeys.Add((new(item), gesture));
        }
        item.Click += (_, _) => Try(action);
        return item;
    }

    /// <summary>Apply a clip operation to the active timeline selection.</summary>
    private void EditSelection(ClipAction operation)
    {
        var clips = timeline.Selection();
        if (selected is { } seq && clips.Length > 0)
            Change(() => document.EditClips(seq.Id, clips, operation));
    }

    /// <summary>Open the requested page in the system browser.</summary>
    private static void OpenWeb(string url)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>Rebuild menu state for the current workspace.</summary>
    private void UpdateMenu()
    {
        menu.Items.Clear();
        commandItems.Clear();
        var layout = new Oak.Views.EditorMenu();
        var heads = layout.Items.OfType<MenuItem>().TakeWhile(h => h != layout.MediaCommands).ToArray();
        layout.Items.Clear();
        var file = layout.FileMenu;
        file.Header = Labels.FileMenu;
        ConfigureItem(layout.NewProject,Labels.NewProject, () => ProjectCommand("--new-project"), "Ctrl+N");
        ConfigureItem(layout.OpenProject,Labels.Open, () => ProjectCommand("--open-project"), "Ctrl+O");
        PopulateRecent();
        file.Items.Add(recentMenu);
        file.Items.Add(BindCommand("openlibrary", Item(Labels.Library, () => ProjectCommand("--open-library"))));
        MenuItem? exportMenu = null;
        if (document != null)
        {
            file.Items.Add(new Separator());
            file.Items.Add(Item(Labels.Import, () => Pick(Operation.Import), "Ctrl+I"));
            file.Items.Add(Item(Labels.ImportSequences, () => Pick(Operation.ImportSequences)));
            exportMenu = new MenuItem { Header = Labels.Translate("ui.ExportDialogs.export", "Export") };
            exportSubtitleMenu.Header = Labels.Translate("ui.Program.subtitles", "Subtitles…");
            exportMenu.Items.Add(Item(Labels.Translate("ui.Program.sequence", "Sequence…"), SequenceExportDialog, "Ctrl+M"));
            exportMenu.Items.Add(Item(Labels.Translate("ui.Program.timeline", "Timeline…"), TimelineExportDialog));
            exportMenu.Items.Add(BindCommand("exportsubtitles", exportSubtitleMenu));
            file.Items.Add(exportMenu);
            file.Items.Add(Item(Labels.Translate("ui.Program.export_queue", "Export queue…"), () => ShowExportQueue()));
            file.Items.Add(Item(Labels.Translate("ui.Program.save", "Save"), () => Pick(Operation.Save, current: true), "Ctrl+S"));
            revertItem.IsEnabled = RevertPath != null;
            file.Items.Add(revertItem);
            if (targetLibrary != null)
                file.Items.Add(Item(Labels.Translate("ui.LibraryCommands.save_as_new_library_project", "Save as new library project"), CopyToLibrary));
            file.Items.Add(Item(Labels.ExportProject, () => Pick(Operation.Save), "Ctrl+Shift+S"));
        }
        file.Items.Add(new Separator());
        if (document == null) file.Items.Add(Item(Labels.Translate("menu.view.preferences", "Preferences"), () => Preferences(false)));
        if (document != null)
            file.Items.Add(BindCommand("closeproj", Item(Labels.Translate("menu.file.close", "Close project"), () => SwitchProject(false))));
        file.Items.Add(Item(Labels.Translate("menu.file.quit", "Quit"), Close, "Ctrl+Q"));
        menu.Items.Add(file);
        if (document == null) menu.Items.Add(BuildLanguageMenu());
        if (document != null)
        {
            foreach (var heading in heads.Skip(1)) menu.Items.Add(heading);
            var edit = layout.EditMenu;
            edit.Header = Labels.EditMenu;
            edit.Items.Insert(0,undoItem);
            edit.Items.Insert(1,redoItem);
            ConfigureItem(layout.SelectAll, Labels.SelectAll, () => timeline.SelectClips(true), "Ctrl+A");
            ConfigureItem(layout.Deselect, Labels.SelectNone, () => timeline.SelectClips(false), "Ctrl+Shift+A");
            ConfigureItem(layout.ToggleEnabled, Labels.ToggleEnabled, () => EditSelection(ClipAction.ToggleEnabled), "Shift+E");
            ConfigureItem(layout.ToggleLinks, Labels.ToggleLinks, () => EditSelection(ClipAction.ToggleLinks), "Ctrl+L");
            ConfigureItem(layout.DeleteClips, Labels.DeleteClips, () => timeline.DeleteSelection());
            // Forward activation to the existing button and honor its enabled state.
            MenuItem Linked(string label, Button button)
            {
                var entry = Item(label, () =>
                {
                    if (button.IsEnabled) button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                });
                entry.Bind(IsEnabledProperty, button.GetObservable(IsEnabledProperty));
                return entry;
            }
            var sequence = layout.SequenceMenu;
            sequence.Header = Labels.SequenceMenu;
            ConfigureItem(layout.CreateCameras,Labels.CreateCameras,CreateCameras);
            BindCommand("seqsettings", ConfigureItem(layout.SequenceSettings,Labels.Properties,()=>right.Select(4)));
            ConfigureItem(layout.CreateSequence,Labels.Create,NewSequenceDialog);
            ConfigureItem(layout.CloseSequence,Labels.Translate("ui.Program.close_sequence","Close sequence"),CloseSequence);
            foreach (var button in new[] { addVideo, addAudio, addCaptionTrack, addTitle, split })
            {
                var linked = Linked(button.Content!.ToString()!, button);
                if (button == addVideo) BindCommand("addvideotrack", linked);
                if (button == addAudio) BindCommand("addaudiotrack", linked);
                sequence.Items.Add(linked);
            }
            file.Items.Insert(file.Items.IndexOf(exportMenu!), BindCommand("importsubtitles", Linked(Labels.ImportCaptions, importCaptions)));
            file.Items.Insert(1, BindCommand("newseq", Item(Labels.Create, NewSequenceDialog)));
            file.Items.Insert(2, BindCommand("projectmanager", Item(Labels.Translate("ui.Program.project_manager", "Project manager"), () => ProjectCommand("--project-manager"))));
            var viewMenu = layout.ViewMenu;
            viewMenu.Header = Labels.ViewMenu;
            ConfigureItem(layout.ZoomIn,Labels.ZoomIn,()=>timeline.Zoom(2));
            ConfigureItem(layout.ZoomOut,Labels.ZoomOut,()=>timeline.Zoom(.5));
            ConfigureItem(layout.ListMode,Labels.ListView,()=>{left.Select(1);SetBrowser(false);});
            ConfigureItem(layout.GridMode,Labels.GridView,()=>{left.Select(1);SetBrowser(true);});
            ConfigureItem(layout.FitGraph,Labels.FitGraph,()=>ZoomGraph(0));
            ConfigureItem(layout.FullScreen,Labels.FullScreen,ToggleFullScreen);
            var playback = layout.PlaybackMenu;
            playback.Header = Labels.PlaybackMenu;
            foreach (var (name, button) in sequenceViewer.TransportCommands())
                playback.Items.Add(Linked(name, button));
            playback.Items.Add(sequenceViewer.ResolutionOptions());
            playback.Items.Add(sequenceViewer.DiagnosticsItem());
            var windowMenu = layout.WindowMenu;
            windowMenu.Header = Labels.WindowMenu;
            // Register a dock activation command in the Window menu.
            void Panel(string id, string label, Action select) =>
                windowMenu.Items.Add(BindCommand(id, Item(label, select)));
            Panel("focussourceviewer", Labels.Source, () => left.FocusPanel(0));
            Panel("focusproject", Labels.Project, () => left.FocusPanel(1));
            Panel("focusmulticam", Labels.Cameras, () => left.FocusPanel(2));
            Panel("focuseffectlibrary", Labels.Effects, () => left.FocusPanel(3));
            Panel("focusinspector", Labels.Inspector, () => right.FocusPanel(0));
            windowMenu.Items.Add(Item(Labels.Properties, () => right.FocusPanel(4)));
            Panel("focushistory", Labels.History, () => right.FocusPanel(1));
            Panel("focuscaptions", Labels.Captions, () => right.FocusPanel(2));
            Panel("focusaiassistant", Labels.Ai, () => right.FocusPanel(3));
            Panel("focustimeline", Labels.Tracks, () => lower.FocusPanel(0));
            Panel("focusnodeeditor", Labels.Nodes, () => center.FocusPanel(1));
            var toolsMenu = layout.ToolsMenu;
            toolsMenu.Header = Labels.ToolsMenu;
            layout.HelpMenu.Header = Labels.HelpMenu;
            ConfigureItem(layout.ActionSearch,Labels.ActionSearch,ShowCommands,"Ctrl+Shift+P");
            layout.HelpMenu.Items.Add(Item(Local("重新打开设置向导…","Run setup again…"), () => _ = StartupSetup(true)));
            layout.HelpMenu.Items.Add(Item(Local("任务与消息…","Tasks and messages…"), ShowActivity));
            InstallPresets(windowMenu, left, "edit");
            InstallPresets(layout.EffectsWindows, null, "effects");
            BindCommand("bugreport",ConfigureItem(layout.Report,Labels.Translate("menu.help.bug_report","Report a Bug…"),()=>OpenWeb(AboutBugReportUrl)));
            BindCommand("feedback",ConfigureItem(layout.Feedback,Labels.Translate("menu.help.feedback","Send Feedback…"),()=>OpenWeb(AboutFeedbackUrl)));
            BindCommand("about",ConfigureItem(layout.About,Labels.About,ShowAbout));
            ExtendMenu(file, edit, sequence, playback, viewMenu, windowMenu, toolsMenu);
            PrepareWorkspaceMenus(layout,heads);
        }
    }

    /// <summary>Lay out controls in one row.</summary>
    private static StackPanel Row(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    /// <summary>Pair a caption with its input and accessible name.</summary>
    private static StackPanel Field(string label, Control input)
    {
        Avalonia.Automation.AutomationProperties.SetName(input, label);
        return new() { Spacing = 5, Children = { new TextBlock { Text = label }, input } };
    }

    private void SaveLocal(bool periodic = false, bool forceFixture = false)
    {
        document.ObserveProxy();
        if (!document.Dirty && document.SavedPath != null) return;
        if (App.Smoke && !forceFixture) { document.Tick(); return; }
        try
        {
            if (document.SavedPath == null)
            {
                var folder = Path.Combine(WorkspaceState, "projects");
                Directory.CreateDirectory(folder);
                document.SaveCopy(Path.Combine(folder, $"Oak-{DateTime.Now:yyyyMMdd-HHmmss}-{document.Id:N}.ove"));
                RememberProject(document.SavedPath!);
                revertItem.IsEnabled = true;
            }
            else if (!periodic) document.Save();
            else if (!document.TryAutosave()) return;
            status.Text = $"{Labels.AutoSave}   {document.SavedPath}   {DateTime.Now:HH:mm:ss}";
        }
        catch
        {
            document.Flush();
            throw;
        }
    }

    /// <summary>Attach the editing session and initialize document views.</summary>
    private void Begin(EditorSession session, string? libraryName = null)
    {
        timelineClosed = false;
        captionClipboard = null;
        document = new(session, recovery, libraryName);
        ReleaseLibrary();
        BuildLayout();
        pageStrip.IsVisible=true;
        UpdateMenu();
        status.Text = Local("自动保存已开启", "Autosave enabled");
        Refresh();
        DockState(left.LoadGroups, true);
        timer.Start();
        if (ExtensionManifest != null) Try(() => StartExtension(ExtensionManifest));
        StartPluginTimer();
    }

    /// <summary>Schedule plug-in callbacks only when OpenFX is enabled.</summary>
    private void StartPluginTimer()
    {
        if (EditorSession.OpenFxEnabled && !pluginTimer.IsEnabled)
        {
            pluginTimer.Tick += (_, _) => Try(() =>
            {
                if (EditorSession.PumpOpenFxDialog()) InvalidateVisual();
                if (!picking) sequenceViewer.IdleOverlay();
                var active = OpenFxRender.Active is { ElapsedMilliseconds: >= 150 } running ? running : null;
                if (active != shownRender)
                {
                    shownRender = active;
                    cancelPlugin.IsEnabled = true;
                    cancelPlugin.IsVisible = active != null;
                }
                if (active != null)
                    cancelPlugin.Content = $"{Labels.CancelPlugin} · {active.Fraction:P0}";
                if (!picking && selected is { } seq && EditorSession.TakeOpenFxSeek() is { } seconds)
                {
                    double frame = Math.Round(Math.Clamp(seconds, 0, pluginDuration) *
                        seq.FrameRate.Numerator / seq.FrameRate.Denominator);
                    if (frame != sequenceViewer.Position) sequenceViewer.Seek(checked((long)frame));
                    else EditorSession.PublishOpenFxTime(sequenceViewer.Position * (double)seq.FrameRate.Denominator /
                        seq.FrameRate.Numerator, pluginDuration);
                }
            });
            pluginTimer.Start();
        }
    }

    /// <summary>Synchronize command state and views after a document change.</summary>
    private void Refresh(bool keepSequenceFields = false)
    {
        effectsView?.Synchronize();
        undoItem.IsEnabled = undo.IsEnabled = CanUndo;
        redoItem.IsEnabled = redo.IsEnabled = CanRedo;
        var sequences = document.Sequences;
        if (!sequences.Any(seq => seq.Id == selection)) selection = !timelineClosed && sequences.Count > 0 ? sequences[0].Id : null;
        // Collect SDK data before starting the preview worker. Its render
        // holds the project lock and can block UI-thread reads for a full seek.
        var sources = document.Sources;
        if (!sources.Any(item => item.Id == sourceViewer.Id)) sourceViewer.Clear();
        UpdateHistory();
        Fill(sequences.FirstOrDefault(seq => seq.Id == selection) is { Name: not null } found ? found : null,
            keepSequenceFields, () => ReloadBrowser(sequences, sources));
    }

    /// <summary>Open footage in the source viewer and select its browser item.</summary>
    private void ShowSource(Footage item)
    {
        ChooseMedia(item);
        if (!MediaWorkspace.IsVisible) left.Select(0);
        if (!MediaWorkspace.IsVisible || sourceViewer.Id != item.Id) LoadFootage(item);
    }

    private void LoadFootage(Footage item)
    {
        sourceViewer.Load(document, item.Id, item.Width, item.Height, item.Width > 0 ? item.Rate : new Rational(30, 1),
            item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length, item.HasAudio, item.Width > 0 ? SourceProxy(item.Id) : null);
    }

    /// <summary>Append one source to the active sequence.</summary>
    private void AppendMedia(Footage item)
    {
        var seq = selected ?? throw new InvalidOperationException(Labels.Select);
        long start = FrameTime.Count(document.Length(seq.Id), seq.FrameRate);
        long count = FrameTime.Count(item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length, seq.FrameRate);
        if (count == 0) throw new InvalidDataException("Unknown media duration");
        var (offset, length) = sourceViewer.SourceSelection(item.Id, seq.FrameRate, count) ?? (0, count);
        Change(() => document.Append(seq.Id, item, start, checked(start + length), offset));
        sequenceViewer.Seek(start);
    }

    private static readonly Sequence DefaultFormat = new(0, Labels.SequenceName, 1920, 1080, new Rational(30, 1));

    /// <summary>Bind sequence views while optionally retaining uncommitted form values.</summary>
    private void Fill(Sequence? value, bool keepSequenceFields = false, Action? beforePreview = null)
    {
        ResetCameras();
        if (selected?.Id != value?.Id)
        {
            selectionRevision++;
            inspectedClip = null;
            document.PublishOpenFxProject(null);
        }
        if (value != null) timelineClosed = false;
        selected = value;
        pluginDuration = document.PublishOpenFxProject(value?.Id);
        selection = value?.Id;
        var seq = value ?? DefaultFormat;
        if (!keepSequenceFields) ResetSequenceFields(seq);
        apply.IsEnabled = value.HasValue;
        var length = value.HasValue ? document.Length(seq.Id) : default;
        var captions = value.HasValue ? document.ReadCaptions(seq.Id) : null;
        addTitle.IsEnabled = addVideo.IsEnabled = addAudio.IsEnabled = split.IsEnabled = value.HasValue;
        RefreshGraph();
        FillCaptions(value, captions);
        var tracks = value.HasValue ? document.Tracks(seq.Id) : [];
        sequenceInformation.Children.Clear();
        sequenceInformation.IsVisible = value.HasValue;
        if (value.HasValue)
        {
            sequenceInformation.Section(Labels.Translate("ui.Program.sequence_overview", "Sequence overview"));
            sequenceInformation.AddSequence(seq, FrameTime.Count(length, seq.FrameRate), tracks, captions!, document.Settings);
        }
        timeline.Load(value, tracks, length, captions);
        beforePreview?.Invoke();
        if (value.HasValue)
            sequenceViewer.Load(document, seq.Id, seq.Width, seq.Height, seq.FrameRate, length, true, SequenceProxy(seq, tracks));
        else sequenceViewer.Clear();
        if (Delivery.IsVisible) BuildDelivery();
    }

    /// <summary>Find the preset corresponding to the edited dimensions.</summary>
    private void MatchResolutionPreset()
    {
        if (updatingSequenceFields) return;
        updatingSequenceFields = true;
        try
        {
            resolutionPreset.SelectedIndex = int.TryParse(width.Text, out int w) && int.TryParse(height.Text, out int h)
                ? PropertyDetails.ResolutionIndex(w, h) : 0;
        }
        finally { updatingSequenceFields = false; }
    }

    /// <summary>Find the preset corresponding to the edited rate.</summary>
    private void MatchFrameRatePreset()
    {
        if (updatingSequenceFields) return;
        updatingSequenceFields = true;
        try
        {
            frameRatePreset.SelectedIndex = long.TryParse(numerator.Text, out long n) && long.TryParse(denominator.Text, out long d)
                ? PropertyDetails.FrameRateIndex(new Rational(n, d)) : 0;
        }
        catch (ArgumentOutOfRangeException) { frameRatePreset.SelectedIndex = 0; }
        finally { updatingSequenceFields = false; }
    }

    /// <summary>Reload editable sequence fields from the document.</summary>
    private void ResetSequenceFields(Sequence seq)
    {
        // A field's local undo history must not reach into a different sequence.
        TextBox[] fields = [title, width, height, numerator, denominator];
        updatingSequenceFields = true;
        try
        {
            foreach (var field in fields) field.IsUndoEnabled = false;
            title.Text = seq.Name;
            width.Text = seq.Width.ToString();
            height.Text = seq.Height.ToString();
            numerator.Text = seq.FrameRate.Numerator.ToString();
            denominator.Text = seq.FrameRate.Denominator.ToString();
            resolutionPreset.SelectedIndex = PropertyDetails.ResolutionIndex(seq.Width, seq.Height);
            frameRatePreset.SelectedIndex = PropertyDetails.FrameRateIndex(seq.FrameRate);
            foreach (var field in fields) field.IsUndoEnabled = true;
            interlaced.IsChecked = seq.Interlaced;
        }
        finally
        {
            foreach (var field in fields) field.IsUndoEnabled = true;
            updatingSequenceFields = false;
        }
    }

    /// <summary>Commit pending changes before another command consumes them.</summary>
    private void EnsureApplied()
    {
        EnsureCueApplied();
        EnsureLayoutApplied();
        EnsureSequenceApplied();
    }

    /// <summary>Apply pending sequence settings before editing its contents.</summary>
    private void EnsureSequenceApplied()
    {
        var seq = selected ?? DefaultFormat;
        if (title.Text != seq.Name || width.Text != seq.Width.ToString() || height.Text != seq.Height.ToString() ||
            numerator.Text != seq.FrameRate.Numerator.ToString() || denominator.Text != seq.FrameRate.Denominator.ToString() ||
            interlaced.IsChecked != seq.Interlaced)
            throw new InvalidOperationException(Labels.Pending);
    }

    // These edits leave the bin, sequence geometry and clip arrangement
    // unchanged. All routes still use the same command and journal hooks.
    private enum RefreshScope { Project, Mixer, AudioSwitch, VideoEffect }

    /// <summary>Refresh affected views after an audio edit.</summary>
    private void ChangeAudio(Action command) => Change(command, scope: RefreshScope.Mixer);
    /// <summary>Refresh affected views after a video effect edit.</summary>
    private void ChangeVideoEffect(Action command) => Change(command, scope: RefreshScope.VideoEffect);

    /// <summary>Reconcile inspector changes with the preview.</summary>
    private void RefreshInspectorEdit(RefreshScope scope)
    {
        if (scope == RefreshScope.Project || selected is not { } sequence)
        {
            Refresh();
            return;
        }
        undoItem.IsEnabled = undo.IsEnabled = CanUndo;
        redoItem.IsEnabled = redo.IsEnabled = CanRedo;
        if (scope == RefreshScope.AudioSwitch) timeline.RefreshSwitches(document.Tracks(sequence.Id));
        // Graph commands carry the native history position, even when the
        // inspector shows a clip on an unrelated track.
        if (inspectedClip.HasValue) RefreshGraph();
        UpdateHistory();
        if (scope == RefreshScope.VideoEffect)
        {
            sequenceViewer.DropRegion();
            sequenceViewer.Redraw();
            ScheduleCameras();
        }
    }

    /// <summary>Execute a document change and refresh dependent views according to its origin.</summary>
    private void Change(Action command, bool fromForm = false, bool fromCue = false, bool fromLayout = false,
        RefreshScope scope = RefreshScope.Project)
    {
        if (!fromCue) EnsureCueApplied();
        if (!fromLayout && !fromCue) EnsureLayoutApplied();
        if (!fromForm && !fromCue && !fromLayout) EnsureSequenceApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        try { command(); }
        catch (EditException)
        {
            Refresh(keepSequenceFields: fromCue || fromLayout);
            throw;
        }
        status.Text = Labels.Changed;
        if (fromCue || fromLayout) Refresh(keepSequenceFields: true);
        else RefreshInspectorEdit(scope);
    }

    /// <summary>Parse sequence properties into a document value.</summary>
    private Sequence Format() => new(selected?.Id ?? 0, title.Text?.Trim() ?? "",
        int.Parse(width.Text!), int.Parse(height.Text!), new Rational(int.Parse(numerator.Text!),
        int.Parse(denominator.Text!)), interlaced.IsChecked == true);

    /// <summary>Create and select a sequence from the form.</summary>
    private void Create()
    {
        var f = Format();
        Change(() => selection = document.Create(f), true);
    }

    /// <summary>Write form values to the active sequence.</summary>
    private void Apply() => Change(() => document.Apply(Format()), true);

    private enum Operation { Open, ImportSequences, Otio, Fcpxml, Save, Video, CleanVideo, ProRes, Wave, TestTone, Import, Library, LibraryImport, ImportCaptions, ExportCaptions }

    /// <summary>Clear the hub before releasing its library handle.</summary>
    private void ReleaseLibrary()
    {
        ClearProjectHub();
        var previous = library;
        library = null;
        try { previous?.Dispose(); }
        catch (Exception error) when (!windowClosed) { Console.Error.WriteLine(error.Message); }
    }

    private Task? opening;

    /// <summary>Open a project from the displayed snapshot.</summary>
    private async Task OpenEntry(LibrarySnapshot snapshot, int index)
    {
        if (picking || document != null) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        status.Text = Labels.Opening;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        copying = cancel;
        try
        {
            var bytes = await Task.Run(() => snapshot.ReadProject(index, cancel.Token), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Begin(EditorSession.RestoreOve(bytes), snapshot.Projects[index].Name);
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); }
        finally
        {
            copying = null;
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

    /// <summary>Read the selected library and optionally remember its location.</summary>
    private async Task LoadLibrary(string path, bool remember = true)
    {
        status.Text = Labels.Reading;
        EditorSession.SetPathMappings("[]");
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        copying = cancel;
        try
        {
            using var pin = new LibraryTarget(path);
            var result = await LibrarySnapshot.CreateAsync(path, cancel.Token);
            if (cancel.IsCancellationRequested)
            {
                result.Dispose();
                cancel.Token.ThrowIfCancellationRequested();
            }
            LibraryTarget target;
            try
            {
                target = new LibraryTarget(path);
                try { pin.Verify(); }
                catch { target.Dispose(); throw; }
            }
            catch { result.Dispose(); throw; }
            ReleaseLibrary();
            targetLibrary?.Dispose();
            targetLibrary = target;
            library = result;
            BeginProjectHub(LibraryHeader(target.Path), target.Path);
            for (int i = 0; i < result.Projects.Count; i++)
            {
                int index = i;
                var entry = result.Projects[i];
                var button = ActionButton(entry.Name, () => opening = OpenLive(result, target, index));

                button.ContextMenu = LibraryMenu(button, target, entry, result, index);
                AddProjectHubRow(button, entry, result.Modified[index]);
            }
            CompleteProjectHub();
            status.Text = result.Projects.Count == 0 ? Labels.Empty : string.Empty;
            if (remember)
            {
                try
                {
                    var next = preferences with { StartWithPostgres = false };
                    next.Save(SettingsFile);
                    preferences = App.Defaults = next;
                    RememberLibrary(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { ReportActivity(OperationError(error), Notice.Error); }
            }
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        finally { copying = null; }
    }

    private Func<Operation, Task<string?>> chooseFile;

    /// <summary>Choose a path using the file type required by the operation.</summary>
    private async Task<string?> ChooseFile(Operation op)
    {
        if (IsExport(op)) return await ChooseExport(op);
        if (op == Operation.TestTone)
        {
            using var tone = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = Labels.Translate("ui.Program.new_test_tone_file_1_khz", "New test tone file (1 kHz, −20 dBFS)"),
                SuggestedFileName = "tone-1kHz.wav", DefaultExtension = "wav", ShowOverwritePrompt = false,
                FileTypeChoices = [new FilePickerFileType("WAV") { Patterns = ["*.wav"] }]
            });
            if (tone == null) return null;
            return tone.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
        }
        if (op is Operation.ImportCaptions or Operation.ExportCaptions)
        {
            var formats = new[] { "srt", "vtt", "ass" }.Select(ext =>
                new FilePickerFileType(ext.ToUpperInvariant()) { Patterns = [$"*.{ext}", $"*.{ext.ToUpperInvariant()}"] }).ToArray();
            using var file = op == Operation.ExportCaptions
                ? await StorageProvider.SaveFilePickerAsync(new() { Title = Labels.SubtitleExport, ShowOverwritePrompt = false,
                    FileTypeChoices = formats, DefaultExtension = "srt" })
                : (await StorageProvider.OpenFilePickerAsync(new() { Title = Labels.ImportCaptions,
                    AllowMultiple = false, FileTypeFilter = formats })).FirstOrDefault();
            if (file == null) return null;
            return file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
        }
        if (op is Operation.Otio or Operation.Fcpxml)
        {
            string ext = op == Operation.Otio ? "otio" : "fcpxml";
            using var output = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = Labels.ExchangeNotice, DefaultExtension = ext, ShowOverwritePrompt = false,
                FileTypeChoices = [new FilePickerFileType(ext.ToUpperInvariant()) { Patterns = [$"*.{ext}"] }]
            });
            if (output == null) return null;
            return output.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
        }
        var ove = new FilePickerFileType("Oak") { Patterns = ["*.ove"] };
        using var item = op == Operation.Save
            ? await StorageProvider.SaveFilePickerAsync(new() { Title = Labels.ExportProject, ShowOverwritePrompt = false, DefaultExtension = "ove", FileTypeChoices = [ove] })
            : (await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = false,
                FileTypeFilter = op == Operation.LibraryImport ? [ove] : op is Operation.Open or Operation.ImportSequences ? [new FilePickerFileType("OVE / OTIO / FCPXML")
                    { Patterns = ["*.ove", "*.OVE", "*.otio", "*.OTIO", "*.fcpxml", "*.FCPXML"] }] : null })).FirstOrDefault();
        if (item == null) return null;
        return item.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
    }

    /// <summary>Collect multiple source files for import.</summary>
    private async Task<string[]?> ChooseImportFiles(bool multiple = true)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = multiple });
        try
        {
            if (files.Count == 0) return null;
            return files.Select(file => file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly)).ToArray();
        }
        finally
        {
            foreach (var file in files) file.Dispose();
        }
    }

    /// <summary>Dispatch the requested picker operation.</summary>
    private async void Pick(Operation op, Guid? trackId = null, bool current = false, bool audioOnly = false, bool relink = false)
    {
        if (picking) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (op == Operation.TestTone)
            {
                if (selected is not { } seq) { status.Text = Labels.Select; return; }
                if (!EditorSession.SupportsTestTone(seq.FrameRate))
                {
                    status.Text = Labels.Translate("ui.Program.a_test_tone_requires_at_least", "A test tone requires at least 0.1 fps.");
                    return;
                }
                EnsureApplied();
                transport.Stop();
            }
            if (IsExport(op) || op is Operation.Otio or Operation.Fcpxml)
            {
                if (exports.Count > 0 && op is (Operation.Otio or Operation.Fcpxml)) { status.Text = Labels.ExportBusy; return; }
                if (selected == null && IsExport(op)) { status.Text = Labels.Select; return; }
                EnsureApplied();
                sequenceViewer.EndOverlay();
                transport.Stop();
            }
            if (op is Operation.Save or Operation.ImportSequences or Operation.Import or Operation.ImportCaptions or Operation.ExportCaptions) EnsureApplied();
            if (op == Operation.Save) sequenceViewer.EndOverlay();
            if (op == Operation.Save && HasWriterLease)
            {
                if (current)
                {
                    if (EditorSession.OpenFxEnabled)
                    {
                        transport.Stop();
                        await DrainPreview();
                    }
                    await SaveLive();
                    return;
                }
                if (pendingCommit is { IsCompleted: false } previous) await previous;
            }
            if (op == Operation.Import && compositor.IsVisible && effectsView is { } view)
            {
                var revision = document.Revision;
                var scene = view.Model.SceneKey;
                var media = view.Model.MediaKey;
                string[]? files = chooseFile == ChooseFile ? await ChooseImportFiles(!relink)
                    : await chooseFile(op) is { } file ? [file] : null;
                if (files is not { Length: > 0 } || document.Revision != revision ||
                    effectsView != view || view.Model.SceneKey != scene || (relink && view.Model.MediaKey != media)) return;
                await ImportIntoComposition(view, files, audioOnly, relink);
                return;
            }
            if (op == Operation.Import && chooseFile == ChooseFile)
            {
                string[]? paths = await ChooseImportFiles();
                if (paths is { Length: > 0 }) await ImportFiles(paths);
                return;
            }
            string? existing = op == Operation.Save && current ? document.SavedPath : null;
            string? path = existing ?? await chooseFile(op);
            if (path == null) return;
            ExportReplacement? replacement = null;
            if (IsExport(op) || op is Operation.Otio or Operation.Fcpxml or Operation.ExportCaptions or Operation.TestTone ||
                (op == Operation.Save && existing == null))
                replacement = await ConfirmExportReplacement(path);
            if (IsExport(op))
            {
                if (!await WaitForExportPreview()) return;
                _ = Export(selected!.Value.Id, path, op, replacement);
            }
            else if (op is Operation.Otio or Operation.Fcpxml or Operation.ImportSequences ||
                op == Operation.Open && Path.GetExtension(path).ToLowerInvariant() is ".otio" or ".fcpxml")
            {
                using var cancel = new CancellationTokenSource();
                copying = cancel;
                status.Text = Labels.ExchangeBusy;
                try
                {
                    if (op is Operation.Open or Operation.ImportSequences)
                    {
                        using var result = await EditorSession.ImportTimelineAsync(path, cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested();
                        if (op == Operation.ImportSequences)
                        {
                            transport.Stop();
                            await DrainPreview();
                            cancel.Token.ThrowIfCancellationRequested();
                            ulong folder = 0;
                            Change(() => folder = document.ImportSequences(result, Path.GetFileNameWithoutExtension(path),
                                (bins.SelectedItem as Folder)?.Id));
                            SelectBinFolder(folder);
                        }
                        else Begin(result.Open());
                    }
                    else
                    {
                        while (document.PreviewPending) await Task.Delay(40, cancel.Token);
                        string expected = op == Operation.Otio ? ".otio" : ".fcpxml";
                        if (!Path.GetExtension(path).Equals(expected, StringComparison.OrdinalIgnoreCase))
                            throw new IOException(Labels.TimelineExport + " " + expected);
                        await document.ExportTimelineAsync(path, cancel.Token, replacement);
                    }
                    status.Text = Path.GetExtension(path).Equals(".ove", StringComparison.OrdinalIgnoreCase)
                        ? $"{Labels.Changed}   {path}" : $"{Labels.ExchangeNotice}   {path}";
                }
                catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
                catch (InvalidDataException) when (op == Operation.ImportSequences)
                {
                    status.Text = Labels.Translate("avalonia.ImportSequencesFailed",
                        "Cannot import sequences. Check the file and destination folder.");
                }
                finally { copying = null; }
            }
            else if (op == Operation.Open) await OpenLocalProject(path);
            else if (op == Operation.Library) await LoadLibrary(path);
            else if (op is Operation.ImportCaptions or Operation.ExportCaptions)
                await TransferCaptions(path, trackId, replacement);
            else
            {
                if (op == Operation.Save && EditorSession.OpenFxEnabled)
                {
                    transport.Stop();
                    await DrainPreview();
                }
                FileAction(op, path, existing != null, replacement);
            }
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private async Task<byte[]> ReadProjectFile(string path)
    {
        using var cancel = new CancellationTokenSource();
        copying = cancel;
        status.Text = $"{Labels.Opening}   {Path.GetFileName(path)}";
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (input.Length > Array.MaxLength) throw new IOException(Local("工程文件过大", "Project file too large"));
            var bytes = new byte[(int)input.Length];
            for (int offset = 0; offset < bytes.Length;)
            {
                int count = Math.Min(bytes.Length - offset, 1024 * 1024);
                await input.ReadExactlyAsync(bytes.AsMemory(offset, count), cancel.Token);
                offset += count;
                status.Text = $"{Labels.Opening}   {Path.GetFileName(path)}   {offset / (double)bytes.Length:P0}";
            }
            cancel.Token.ThrowIfCancellationRequested();
            return bytes;
        }
        finally { copying = null; }
    }

    private async Task OpenLocalProject(string path)
    {
        if (document != null) { OpenRecent(path); return; }
        bool previous = picking;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            var opened = await ReadProjectFile(path);
            Begin(EditorSession.RestoreOve(opened));
            document!.AttachOpenedFile(path, opened);
            openedOve = Path.GetFullPath(path);
            status.Text = $"{Labels.AutoSave}   {openedOve}";
            ResumeLastChat();
            revertItem.IsEnabled = true;
            RememberProject(path);
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); }
        finally
        {
            picking = previous;
            menu.IsEnabled = shellBody.IsEnabled = !previous;
        }
    }

    /// <summary>Route a file command through the active document.</summary>
    private void FileAction(Operation op, string path, bool current = false, ExportReplacement? replacement = null)
    {
        switch (op)
        {
            case Operation.TestTone:
                if (selected is not { } seq) throw new InvalidOperationException(Labels.Select);
                Change(() => document.PlaceTestTone(seq.Id, sequenceViewer.Position, path, replacement));
                break;
            case Operation.Import:
                Change(() => document.Import(path));
                if (document.Sources.LastOrDefault(item => item.Path == path) is { Id: not 0 } source)
                {
                    ShowSource(source);
                    if (preferences.AutoProxy && source.Width > 0 && !source.IsStill) _ = EncodeProxy(source.Id);
                }
                status.Text = $"{Labels.Imported}   {Path.GetFileName(path)}";
                break;
            case Operation.Save:
                EnsureApplied();
                if (current) document.Save();
                else if (HasWriterLease)
                {
                    document.ExportOve(path, replacement);
                    status.Text = $"{Labels.Saved}   {path}";
                    break;
                }
                else
                {
                    document.SaveCopy(path, replacement);
                    if (LeaseBanner.IsVisible) { LeaseBanner.IsVisible = false; Title = Path.GetFileName(path) + " — " + Labels.WindowTitle; }
                }
                revertItem.IsEnabled = true;
                RememberProject(path);
                status.Text = document.RetainedBackup is { } backup
                    ? $"{Labels.Saved}   {path}   ·   {Labels.Translate("ui.Program.backup_retained", "Backup retained")}   {backup}"
                    : $"{Labels.Saved}   {path}";
                break;
        }
    }

    /// <summary>Determine whether timeline commands own keyboard focus.</summary>
    private bool TimelineKeyboardContext(object? sender) =>
        timeline.IsKeyboardFocusWithin ||
        sender is Window window && !ReferenceEquals(window, this) &&
        ReferenceEquals(TopLevel.GetTopLevel(timeline), window);

    /// <summary>Protect native text and picker editing gestures.</summary>
    private static bool TextOrPickerHasFocus(KeyEventArgs e)
    {
        if (e.Source is TextBox or ComboBox or Slider) return true;
        TopLevel? top = e.Source is TopLevel level ? level :
            e.Source is Avalonia.Visual visual ? TopLevel.GetTopLevel(visual) : null;
        return top?.FocusManager?.GetFocusedElement() is TextBox or ComboBox or Slider;
    }

    /// <summary>Route window key events to workspace commands.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Delivery.IsVisible && !picking && copying == null)
        {
            if (e.Handled) return;
            if (e.Key == Key.Escape && !TextOrPickerHasFocus(e)) { SelectPage("edit"); e.Handled = true; }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.S or Key.N or Key.O or Key.Q or Key.OemComma)
                HandleShortcut(this,e);
            return;
        }
        if (!compositor.IsVisible) HandleShortcut(this, e);
    }

    /// <summary>Resolve shortcuts according to focus, modifiers and active work.</summary>
    internal void HandleShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && caching != null)
        {
            caching.Cancel();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && copying != null)
        {
            copying.Cancel();
            e.Handled = true;
            return;
        }
        if (e.Handled || picking) return;
        if (e != redirected && redirects.Count != 0 && redirects.ContainsKey(new(e.Key, e.KeyModifiers)) &&
            (e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox)) return;
        const KeyModifiers ctrl = KeyModifiers.Control;
        if (e.Key == Key.Q && e.KeyModifiers == ctrl)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == Key.OemComma && e.KeyModifiers == ctrl)
        {
            Preferences(false);
            e.Handled = true;
            return;
        }
        if (document == null)
        {
            if (e.KeyModifiers != ctrl) return;
            if (e.Key == Key.N) Try(() => opening = NewProject());
            else if (e.Key == Key.L && shortcutFile["openlibrary"] == null) Pick(Operation.Library);
            else if (e.Key == Key.O) Pick(Operation.Open);
            else return;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.OemTilde && e.KeyModifiers == KeyModifiers.None &&
            e.Source is not TextBox && FocusManager?.GetFocusedElement() is not TextBox)
        {
            if (sender is Window floating && floating != this)
                floating.WindowState = floating.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else TogglePanel();
            e.Handled = true;
            return;
        }
        // A numeric inspector field can key its pending value without first
        // losing focus. Ordinary text editors retain their own shortcuts.
        if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Alt &&
            quickTargets.Any(t => t.Field.Row.IsKeyboardFocusWithin))
        {
            Try(QuickKeyframe);
            e.Handled = true;
            return;
        }
        if (CaptionKey(e)) { e.Handled = true; return; }
        if (e.Key == Key.Escape && CancelGraphGesture()) { e.Handled = true; return; }
        if (e.Key == Key.Escape && timeline.CancelDrag()) { e.Handled = true; return; }
        // An empty text undo stack must never fall through to project history.
        if (e.Key is Key.X or Key.C or Key.V or Key.I or Key.O or Key.M or Key.Z or Key.Y or Key.K or Key.A or Key.E or Key.L && (e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox))
            return;
        if (BrowserDelete(e)) { e.Handled = true; return; }
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && !TextOrPickerHasFocus(e) &&
            (sourceViewer.IsKeyboardFocusWithin || sequenceViewer.IsKeyboardFocusWithin))
        {
            (sourceViewer.IsKeyboardFocusWithin ? sourceViewer : sequenceViewer).TransportKey(Key.Space);
            e.Handled = true;
            return;
        }
        if (e.Source is not TextBox && FocusManager?.GetFocusedElement() is not TextBox &&
            TimelineKeyboardContext(sender) && TimelineKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }
        // The timeline owns Space even when focus is on a toolbar/header button,
        // and a detached timeline window has no panel ancestor on its key route.
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None &&
            !TextOrPickerHasFocus(e) && TimelineKeyboardContext(sender))
        {
            e.Handled = true;
            sequenceViewer.TransportKey(Key.Space);
            return;
        }
        if ((camerasVisible || timeline.IsKeyboardFocusWithin && timeline.SelectedClipCount > 0) && e.Key is >= Key.D1 and <= Key.D9 && e.KeyModifiers is KeyModifiers.None or ctrl &&
            e.Source is not TextBox && FocusManager?.GetFocusedElement() is not TextBox)
        {
            Try(() => SelectAngle(e.Key - Key.D1, shortcut: true, noCut: e.KeyModifiers == ctrl));
            e.Handled = true;
            return;
        }
        switch (e.KeyModifiers, e.Key)
        {
            case (KeyModifiers.None, Key.OemQuestion) when e.Source is not TextBox && FocusManager?.GetFocusedElement() is not TextBox:
                ShowCommands(); break;
            case (KeyModifiers.None, Key.F12): SwitchProject(true); break;
            case (KeyModifiers.Shift, Key.F10): Try(EditProjectSettings); break;
            case (KeyModifiers.Shift, Key.B) when timeline.IsKeyboardFocusWithin: Try(timeline.SelectBefore); break;
            case (KeyModifiers.Shift, Key.A) when timeline.IsKeyboardFocusWithin: Try(timeline.SelectAfter); break;
            case (KeyModifiers.None, Key.F11): ToggleFullScreen(); break;
            case (ctrl | KeyModifiers.Shift, Key.N): Try(NewSequenceDialog); break;
            case (ctrl, Key.N): Try(() => ProjectCommand("--new-project")); break;
            case (ctrl, Key.O): Try(() => ProjectCommand("--open-project")); break;
            case (ctrl | KeyModifiers.Shift, Key.L) when shortcutFile["openlibrary"] == null: Try(() => ProjectCommand("--open-library")); break;
            case (KeyModifiers.Shift, Key.E) when timeline.IsKeyboardFocusWithin: Try(() => EditSelection(ClipAction.ToggleEnabled)); break;
            case (ctrl, Key.L) when timeline.IsKeyboardFocusWithin: Try(() => EditSelection(ClipAction.ToggleLinks)); break;
            case (ctrl, Key.A) when mediaScroll.IsKeyboardFocusWithin: SelectAllMedia(true); break;
            case (ctrl | KeyModifiers.Shift, Key.A) when mediaScroll.IsKeyboardFocusWithin: SelectAllMedia(false); break;
            case (ctrl, Key.A) when timeline.IsEffectivelyVisible: timeline.SelectClips(true); break;
            case (ctrl | KeyModifiers.Shift, Key.A) when timeline.IsEffectivelyVisible: timeline.SelectClips(false); break;
            case (KeyModifiers.None or KeyModifiers.Shift, Key.Delete or Key.Back)
                when timeline.IsKeyboardFocusWithin && e.Source is not TextBox && (timeline.Selection().Length != 0 || timeline.SelectedCues.Count != 0 || timeline.SelectedTransition != null):
                timeline.DeleteSelection(e.KeyModifiers == KeyModifiers.Shift);
                break;
            case (KeyModifiers.None, Key.F2) when timeline.IsKeyboardFocusWithin: RenameClip(); break;
            case (ctrl, Key.R) when timeline.IsKeyboardFocusWithin: EditSpeed(); break;
            case (ctrl, Key.D) when timeline.IsKeyboardFocusWithin: Try(() => RunClip(EditOperation.DuplicateClips)); break;
            case (ctrl | KeyModifiers.Shift, Key.D) when timeline.IsKeyboardFocusWithin: Try(() => RunClip(EditOperation.AddDefaultTransition)); break;
            case (KeyModifiers.None, Key.OemOpenBrackets) when timeline.IsKeyboardFocusWithin: Try(() => TrimAtPlayhead(true)); break;
            case (KeyModifiers.None, Key.OemCloseBrackets) when timeline.IsKeyboardFocusWithin: Try(() => TrimAtPlayhead(false)); break;
            case (KeyModifiers.None, Key.OemBackslash) when timeline.IsKeyboardFocusWithin: Try(timeline.ToggleFit); break;
            case (KeyModifiers.Shift, Key.Space) when TimelineKeyboardContext(sender): Try(PlayMarked); break;
            case (KeyModifiers.Alt, Key.Left) when timeline.IsKeyboardFocusWithin: Try(() => Nudge(-1)); break;
            case (KeyModifiers.Alt, Key.Right) when timeline.IsKeyboardFocusWithin: Try(() => Nudge(1)); break;
            case (ctrl, Key.C) when timeline.IsKeyboardFocusWithin: Try(() => CopySelection(false)); break;
            case (ctrl, Key.X) when timeline.IsKeyboardFocusWithin: Try(() => CopySelection(true)); break;
            case (ctrl, Key.V) when timeline.IsKeyboardFocusWithin: Try(() => PasteSelection(false)); break;
            case (ctrl | KeyModifiers.Shift, Key.V) when timeline.IsKeyboardFocusWithin: Try(() => PasteSelection(true)); break;
            case (KeyModifiers.None, Key.I) when timeline.IsKeyboardFocusWithin: Try(() => MarkRange(true)); break;
            case (KeyModifiers.None, Key.O) when timeline.IsKeyboardFocusWithin: Try(() => MarkRange(false)); break;
            case (KeyModifiers.None, Key.M) when timeline.IsKeyboardFocusWithin: Try(() => SetMarker(true)); break;
            case (ctrl, Key.K) when split.IsEnabled: Try(SplitTargets); break;
            case (KeyModifiers.Alt, Key.K) when !TextOrPickerHasFocus(e): Try(QuickKeyframe); break;
            case (ctrl, Key.M): Try(SequenceExportDialog); break;
            case (ctrl, Key.I): Pick(Operation.Import); break;
            case (ctrl, Key.S): Pick(Operation.Save, current: true); break;
            case (ctrl | KeyModifiers.Shift, Key.S): Pick(Operation.Save); break;
            case (ctrl, Key.Z) when undo.IsEnabled: Try(() => HistoryStep(false)); break;
            case (ctrl, Key.Y) when redo.IsEnabled:
            case (ctrl | KeyModifiers.Shift, Key.Z) when redo.IsEnabled: Try(() => HistoryStep(true)); break;
            default: return;
        }
        e.Handled = true;
    }
}
