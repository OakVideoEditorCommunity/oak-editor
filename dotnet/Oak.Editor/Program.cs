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

    private static void Stage(string step)
    {
        if (UseOpenFxWorker || NoOpenFx || recovery.HasValue)
            Console.WriteLine($"Startup pid={Environment.ProcessId} step={step} elapsed={startup.ElapsedMilliseconds}ms");
    }
    private static readonly System.Diagnostics.Stopwatch startup = System.Diagnostics.Stopwatch.StartNew();
    private static string? readManifest;
    private static string? openFxWarning;
    private static bool editExtension;
    internal static bool Smoke { get; private set; }
    internal static EditorPreferences Defaults = new();
    internal static bool SdrPreview { get; private set; }
    internal static bool NoOpenFx { get; private set; }

    internal static bool UseOpenFxWorker { get; private set; }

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
    private static void CheckOpenFxStartup()
    {
        var start = Workspace.EditorProcess();
        start.ArgumentList.Add("--probe-ofx");
        start.RedirectStandardInput = true;
        using var child = System.Diagnostics.Process.Start(start) ?? throw new IOException("OpenFX probe");
        Stage($"preflight pid={child.Id}");
        child.StandardInput.Close();
        if (!child.WaitForExit(15000))
        {
            try { child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (child.HasExited) { }
            throw new TimeoutException("OpenFX discovery timed out");
        }
        if (child.ExitCode != ProbeSuccess)
            throw new IOException($"OpenFX discovery failed ({child.ExitCode})");
    }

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
        bool logging = !args.Contains("--smoke") && args is not ["--library-add", ..] and not ["--sqlite-location"];
        var log = logging ? DesktopLog.Start(args.Any(a => a is "--no-ofx" or "--safe-mode" or "--ofx-worker")) : null;
#if OAK_DESKTOP
        if (args is ["--smoke", "surface"])
            return new WindowBackend().Configure(AppBuilder.Configure<SurfaceSmoke>()).StartWithClassicDesktopLifetime(args);
#endif
        if (!recovery.HasValue)
        {
            try
            {
                string engine = EngineLifetime.BindPreviewEngine();
                if (log != null)
                {
                    log.Write(1, $"Quercus engine: {engine}");
                    EngineLog.Configure(log.Minimum, log.Write);
                }
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Console.Error.WriteLine(error.Message);
                StartupMonitor.Ready();
                return 1;
            }
        }
        if (args is ["--probe-ofx"] && Console.IsInputRedirected)
        {
            try
            {
                EditorSession.EnableOpenFxInProcess();
                return ProbeSuccess;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
            finally { EngineLifetime.Shutdown(); }
        }
        var openFx = OpenFxStartup.Disabled;
        try
        {
            if (args is ["--library-add"] or ["--library-add", "--ofx"] && Console.IsInputRedirected)
            {
                if (args.Length == 1) return Workspace.LibraryWorker();
                try
                {
                    EditorSession.EnableOpenFxInProcess();
                    return Workspace.LibraryWorker();
                }
                finally { EngineLifetime.Shutdown(); }
            }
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
            if (args is ["--smoke", "multitrack"] && Environment.GetEnvironmentVariable("OAK_TEST_OFX") == "1")
                openFx = OpenFxStartup.Required;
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

    internal static void Adopt(Workspace next, IClassicDesktopStyleApplicationLifetime desktop)
    {
        workspace = next;
        desktop.MainWindow = next;
    }

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme { DensityStyle = DensityStyle.Compact });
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
        // Non-proxy smoke fixtures must not start background encoding.
        if (smoke) Defaults = Defaults with { AutoProxy = false };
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
                        await window.VerifyStartupSetup();
                        window.VerifyLanguageMenu();
                        window.Close();
                    }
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
                    else if (media == "ofx") await window.VerifyOpenFx();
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

internal sealed partial class Workspace : Window
{
    // Desktop smoke tests must not read or write the user's recovery journal,
    // remembered database, project leases or library backups.
    private static string WorkspaceState => App.Smoke &&
        Environment.GetEnvironmentVariable("OAK_SMOKE_STATE") is { } state && Path.IsPathFullyQualified(state)
            ? state : OakPaths.Current.State;

    private readonly string recovery = Path.Combine(WorkspaceState, "recovery");
    private readonly TextBlock status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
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
    private readonly Menu menu = new();
    private readonly MenuItem undoItem, redoItem;
    private ProjectDocument document = null!;
    private ulong? selection;
    private bool timelineClosed;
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
    private CancellationTokenSource? copying;

    public Workspace()
    {
        AttachShortcuts(this);
        if (!App.Smoke && File.Exists(ShortcutPath))
        {
            try { SetShortcuts(Shortcuts.Load(ShortcutPath)); }
            catch (Exception error) { status.Text = error.Message; }
        }
        revertItem = Item(Labels.Translate("menu.file.revert", "Revert"), () => SwitchProject(true), "F12");
        chooseFile = ChooseFile;
        FontSize = 12;
        Title = Labels.WindowTitle;
        sourceViewer = new Viewer(transport, Labels.Source, error => status.Text = error);
        sequenceViewer = new Viewer(transport, Labels.Timeline, error => status.Text = error, scopes: true);
        Width = 1600;
        Height = 900;
        MinWidth = 880;
        MinHeight = 480;
        undo = ActionButton(Labels.Undo, () => HistoryStep(false), "Ctrl+Z");
        redo = ActionButton(Labels.Redo, () => HistoryStep(true), "Ctrl+Shift+Z");
        apply = ActionButton(Labels.Apply, Apply);
        undoItem = Item(Labels.Undo, () => HistoryStep(false), "Ctrl+Z");
        redoItem = Item(Labels.Redo, () => HistoryStep(true), "Ctrl+Shift+Z");
        var shell = new DockPanel { Margin = new Thickness(4) };
        DockPanel.SetDock(menu, Dock.Top);
        shell.Children.Add(menu);
        UpdateMenu();
        DockPanel.SetDock(status, Dock.Bottom);
        shell.Children.Add(status);
        cancelPlugin = ActionButton(Labels.CancelPlugin, () =>
        {
            // Saving can retire this frame before the next progress tick. Consume
            // the click even then, without forwarding it to a newer render.
            cancelPlugin!.IsEnabled = false;
            shownRender?.Cancel();
        });
        cancelPlugin.IsVisible = false;
        DockPanel.SetDock(cancelPlugin, Dock.Bottom);
        shell.Children.Add(cancelPlugin);
        stopExtensionButton = ActionButton(Labels.StopExtension, StopExtension);
        stopExtensionButton.IsVisible = false;
        DockPanel.SetDock(stopExtensionButton, Dock.Bottom);
        shell.Children.Add(stopExtensionButton);
        exportPanel.Content = exportRows;
        DockPanel.SetDock(exportPanel, Dock.Bottom);
        shell.Children.Add(exportPanel);
        shell.Children.Add(shellBody);
        Content = shell;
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
            if (document?.Tick() == true) status.Text = $"{Labels.AutoSave}   {DateTime.Now:HH:mm:ss}";
        });
        Closing += (_, e) =>
        {
            EndEyedropper(false);
            if (exports.Count > 0) { status.Text = Labels.ExportBusy; e.Cancel = true; return; }
            if (HasWriterLease && proxyCancel != null) { status.Text = Labels.CancelProxy; e.Cancel = true; return; }
            if (extensionToken != null) EndExtensionEdit(false);
            if (picking) { copying?.Cancel(); e.Cancel = true; return; }
            if (document == null) return;
            try
            {
                EnsureApplied();
                sequenceViewer.EndOverlay();
                transport.Stop();
                if (EditorSession.OpenFxEnabled && document.PreviewPending)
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
                document.Flush();
                DockState(left.SaveGroups, false);
            }
            catch (Exception error) { status.Text = error.Message; e.Cancel = true; }
        };
        Closed += (_, _) => StopClients();
    }

    internal void ShowOpenFxWarning(string warning)
    {
        string message = $"{warning} Use \"{Labels.TrustPlugins}\" to retry.";
        status.Text = string.IsNullOrWhiteSpace(status.Text) ? message : $"{status.Text} · {message}";
    }

    private async Task DrainPreview()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!windowClosed && document.PreviewPending)
        {
            OpenFxRender.Active?.Cancel();
            await Task.Delay(40, timeout.Token);
        }
    }

    private async void CloseAfterPreview()
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try { await DrainPreview(); }
        catch (Exception error) { status.Text = error.Message; return; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
        if (!windowClosed) Close();
    }

    // Also called if the desktop loop unwinds before Closed is delivered.
    private readonly ClientShutdown shutdown = new();

    internal bool AudioDrained()
    {
        try { return transport.Drained.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException error) { Console.Error.WriteLine(error.Message); return false; }
    }

    internal bool StopClients()
    {
        foreach (var job in exports.Values.ToArray()) job.Cancel();
        caching?.Cancel();
        updateLifetime.Cancel();
        CancelAssistantForReset();
        pluginTimer.Stop();
        windowClosed = true;
        camerasVisible = false;
        return shutdown.Stop(StopExtension, stopReader.Dispose, () => proxyCancel?.Cancel(), timer.Stop,
            StopBrowser, () => timeline?.Thumbnails.Stop(), () => timeline?.Waves.Stop(),
            ResetCameras, transport.Dispose, sourceViewer.Clear, sequenceViewer.Clear,
            ReleaseLibrary, DetachLibrary, () => targetLibrary?.Dispose(), () => document?.Dispose());
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) { status.Text = error.Message; }
    }

    private Button ActionButton(string label, Action action, string? shortcut = null)
    {
        var button = new Button { Content = label };
        if (shortcut != null) ToolTip.SetTip(button, shortcut);
        button.Click += (_, _) => Try(action);
        return button;
    }

    private MenuItem Item(string caption, Action action, string? shortcut = null)
    {
        var item = new MenuItem { Header = caption };
        if (shortcut != null)
        {
            var gesture = KeyGesture.Parse(shortcut);
            item.InputGesture = DisplayGesture(gesture);
            menuKeys.Add((new(item), gesture));
        }
        item.Click += (_, _) => Try(action);
        return item;
    }

    private void EditSelection(ClipAction operation)
    {
        var clips = timeline.Selection();
        if (selected is { } seq && clips.Length > 0)
            Change(() => document.EditClips(seq.Id, clips, operation));
    }

    private static void OpenWeb(string url)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void UpdateMenu()
    {
        menu.Items.Clear();
        commandItems.Clear();
        var file = new MenuItem { Header = Labels.FileMenu };
        file.Items.Add(Item(Labels.NewProject, () => ProjectCommand("--new-project"), "Ctrl+N"));
        file.Items.Add(Item(Labels.Open, () => ProjectCommand("--open-project"), "Ctrl+O"));
        PopulateRecent();
        file.Items.Add(recentMenu);
        file.Items.Add(BindCommand("openlibrary", Item(Labels.Library, () => ProjectCommand("--open-library"))));
        MenuItem? exportMenu = null;
        if (document != null)
        {
            file.Items.Add(new Separator());
            file.Items.Add(Item(Labels.Import, () => Pick(Operation.Import), "Ctrl+I"));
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
            var edit = new MenuItem { Header = Labels.EditMenu };
            edit.Items.Add(undoItem);
            edit.Items.Add(redoItem);
            edit.Items.Add(new Separator());
            edit.Items.Add(Item(Labels.SelectAll, () => timeline.SelectClips(true), "Ctrl+A"));
            edit.Items.Add(Item(Labels.SelectNone, () => timeline.SelectClips(false), "Ctrl+Shift+A"));
            edit.Items.Add(new Separator());
            edit.Items.Add(Item(Labels.ToggleEnabled, () => EditSelection(ClipAction.ToggleEnabled), "Shift+E"));
            edit.Items.Add(Item(Labels.ToggleLinks, () => EditSelection(ClipAction.ToggleLinks), "Ctrl+L"));
            edit.Items.Add(Item(Labels.DeleteClips, () => timeline.DeleteSelection()));
            menu.Items.Add(edit);
            MenuItem Group(string header, params (string Name, Action Run)[] commands)
            {
                var group = new MenuItem { Header = header };
                foreach (var command in commands) group.Items.Add(Item(command.Name, command.Run));
                menu.Items.Add(group);
                return group;
            }
            MenuItem Linked(string label, Button button)
            {
                var entry = Item(label, () =>
                {
                    if (button.IsEnabled) button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                });
                entry.Bind(IsEnabledProperty, button.GetObservable(IsEnabledProperty));
                return entry;
            }
            var sequence = new MenuItem { Header = Labels.SequenceMenu };
            sequence.Items.Add(Item(Labels.CreateCameras, CreateCameras));
            sequence.Items.Add(BindCommand("seqsettings", Item(Labels.Properties, () => right.Select(4))));

            sequence.Items.Add(Item(Labels.Create, NewSequenceDialog));
            sequence.Items.Add(Item(Labels.Translate("ui.Program.close_sequence", "Close sequence"), CloseSequence));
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
            var viewMenu = Group(Labels.ViewMenu, (Labels.ZoomIn, () => timeline.Zoom(2)), (Labels.ZoomOut, () => timeline.Zoom(.5)),
                (Labels.ListView, () => { left.Select(1); SetBrowser(false); }),
                (Labels.GridView, () => { left.Select(1); SetBrowser(true); }),
                (Labels.FitGraph, () => ZoomGraph(0)),
                (Labels.FullScreen, ToggleFullScreen));
            menu.Items.Add(sequence);
            var playback = new MenuItem { Header = Labels.PlaybackMenu };
            foreach (var (name, button) in sequenceViewer.TransportCommands())
                playback.Items.Add(Linked(name, button));
            playback.Items.Add(sequenceViewer.ResolutionOptions());
            playback.Items.Add(Item(DiagnosticsTitle, ShowPlaybackDiagnostics));
            menu.Items.Add(playback);
            var windowMenu = Group(Labels.WindowMenu);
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
            var toolsMenu = Group(Labels.ToolsMenu);
            var help = Group(Labels.HelpMenu, (Labels.ActionSearch, ShowCommands),
                (Labels.Translate("menu.help.bug_report", "Report a Bug…"), () => OpenWeb(AboutBugReportUrl)),
                (Labels.Translate("menu.help.feedback", "Send Feedback…"), () => OpenWeb(AboutFeedbackUrl)),
                (Labels.About, ShowAbout));
            BindCommand("bugreport", (MenuItem)help.Items[1]!);
            BindCommand("feedback", (MenuItem)help.Items[2]!);
            BindCommand("about", (MenuItem)help.Items[3]!);
            ExtendMenu(file, edit, sequence, playback, viewMenu, windowMenu, toolsMenu);
        }
    }

    private static StackPanel Row(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    private static StackPanel Field(string label, Control input)
    {
        Avalonia.Automation.AutomationProperties.SetName(input, label);
        return new() { Spacing = 5, Children = { new TextBlock { Text = label }, input } };
    }

    private void Begin(EditorSession session, string? libraryName = null)
    {
        timelineClosed = false;
        captionClipboard = null;
        document = new(session, recovery, libraryName);
        ReleaseLibrary();
        BuildLayout();
        UpdateMenu();
        status.Text = Labels.WorkingCopy;
        Refresh();
        DockState(left.LoadGroups, true);
        timer.Start();
        if (ExtensionManifest != null) Try(() => StartExtension(ExtensionManifest));
        StartPluginTimer();
    }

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

    private void Refresh(bool keepSequenceFields = false)
    {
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

    private void ShowSource(Footage item)
    {
        ChooseMedia(item);
        left.Select(0);
        sourceViewer.Load(document, item.Id, item.Width, item.Height, item.Width > 0 ? item.Rate : new Rational(30, 1),
            item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length, item.HasAudio, item.Width > 0 ? SourceProxy(item.Id) : null);
    }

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
    }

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

    private void EnsureApplied()
    {
        EnsureCueApplied();
        EnsureLayoutApplied();
        EnsureSequenceApplied();
    }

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

    private void ChangeAudio(Action command) => Change(command, scope: RefreshScope.Mixer);
    private void ChangeVideoEffect(Action command) => Change(command, scope: RefreshScope.VideoEffect);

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

    private Sequence Format() => new(selected?.Id ?? 0, title.Text?.Trim() ?? "",
        int.Parse(width.Text!), int.Parse(height.Text!), new Rational(int.Parse(numerator.Text!),
        int.Parse(denominator.Text!)), interlaced.IsChecked == true);

    private void Create()
    {
        var f = Format();
        Change(() => selection = document.Create(f), true);
    }

    private void Apply() => Change(() => document.Apply(Format()), true);

    private enum Operation { Open, Otio, Fcpxml, Save, Video, CleanVideo, ProRes, Wave, TestTone, Import, Library, LibraryImport, ImportCaptions, ExportCaptions }

    private void ReleaseLibrary()
    {
        ClearProjectHub();
        var previous = library;
        library = null;
        try { previous?.Dispose(); }
        catch (Exception error) when (!windowClosed) { Console.Error.WriteLine(error.Message); }
    }

    private Task? opening;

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
        catch (Exception error) { status.Text = error.Message; }
        finally
        {
            copying = null;
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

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
                { status.Text = error.Message; }
            }
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        finally { copying = null; }
    }

    private Func<Operation, Task<string?>> chooseFile;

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
                FileTypeFilter = op == Operation.LibraryImport ? [ove] : op == Operation.Open ? [new FilePickerFileType("OVE / OTIO / FCPXML")
                    { Patterns = ["*.ove", "*.OVE", "*.otio", "*.OTIO", "*.fcpxml", "*.FCPXML"] }] : null })).FirstOrDefault();
        if (item == null) return null;
        return item.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
    }

    private async Task<string[]?> ChooseImportFiles()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true });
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

    private async void Pick(Operation op, Guid? trackId = null, bool current = false)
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
            if (op is Operation.Save or Operation.Import or Operation.ImportCaptions or Operation.ExportCaptions) EnsureApplied();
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
            else if (op is Operation.Otio or Operation.Fcpxml ||
                op == Operation.Open && Path.GetExtension(path).ToLowerInvariant() is ".otio" or ".fcpxml")
            {
                using var cancel = new CancellationTokenSource();
                copying = cancel;
                status.Text = Labels.ExchangeBusy;
                try
                {
                    if (op == Operation.Open)
                    {
                        using var result = await EditorSession.ImportTimelineAsync(path, cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested();
                        Begin(result.Open());
                    }
                    else
                    {
                        while (document.PreviewPending) await Task.Delay(40, cancel.Token);
                        string expected = op == Operation.Otio ? ".otio" : ".fcpxml";
                        if (!Path.GetExtension(path).Equals(expected, StringComparison.OrdinalIgnoreCase))
                            throw new IOException(Labels.TimelineExport + " " + expected);
                        await document.ExportTimelineAsync(path, cancel.Token, replacement);
                    }
                    status.Text = $"{Labels.ExchangeNotice}   {path}";
                }
                catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
                finally { copying = null; }
            }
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
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private void FileAction(Operation op, string path, bool current = false, ExportReplacement? replacement = null)
    {
        switch (op)
        {
            case Operation.Open:
                Begin(EditorSession.RestoreOve(File.ReadAllBytes(path)));
                openedOve = Path.GetFullPath(path);
                ResumeLastChat();
                revertItem.IsEnabled = true;
                RememberProject(path);
                break;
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
                else document.SaveCopy(path, replacement);
                revertItem.IsEnabled = true;
                RememberProject(path);
                status.Text = document.RetainedBackup is { } backup
                    ? $"{Labels.Saved}   {path}   ·   {Labels.Translate("ui.Program.backup_retained", "Backup retained")}   {backup}"
                    : $"{Labels.Saved}   {path}";
                break;
        }
    }

    private bool TimelineKeyboardContext(object? sender) =>
        timeline.IsKeyboardFocusWithin ||
        sender is Window window && !ReferenceEquals(window, this) &&
        ReferenceEquals(TopLevel.GetTopLevel(timeline), window);

    private static bool TextOrPickerHasFocus(KeyEventArgs e)
    {
        if (e.Source is TextBox or ComboBox or Slider) return true;
        TopLevel? top = e.Source is TopLevel level ? level :
            e.Source is Avalonia.Visual visual ? TopLevel.GetTopLevel(visual) : null;
        return top?.FocusManager?.GetFocusedElement() is TextBox or ComboBox or Slider;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        HandleShortcut(this, e);
    }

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
        if (e.Source is not TextBox && FocusManager?.GetFocusedElement() is not TextBox &&
            TimelineKey(e.Key, e.KeyModifiers))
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
