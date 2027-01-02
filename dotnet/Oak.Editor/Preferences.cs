using Avalonia.Platform.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Oak.Application;

internal sealed partial class Workspace
{
    private static string SettingsFile => Path.Combine(OakPaths.Current.Config, "preferences.json");
    private EditorPreferences preferences = App.Defaults;

    /// <summary>The selected language is applied before constructing controls at the next launch.</summary>
    private void Preferences(bool proxies, bool audioTab = false, bool aiTab = false)
    {
        // Localize preference controls.
        string T(string key, string zh, string en) => Labels.Translate(key, Local(zh, en));
        var packs = new LanguagePacks(App.Smoke ? [] : LanguagePacks.Directories(), preferences.Language);
        var codes = new[] { "" }.Concat(packs.Codes).ToArray();
        var model = new Oak.Views.PreferencesModel(
            T("preferences.title", "偏好设置", "Preferences"), Labels.Apply, Labels.Translate("ui.CameraWizard.cancel","Cancel"),
            T("preferences.section.general", "常规", "General"), T("preferences.section.proxy", "代理", "Proxy"),
            T("preferences.language", "语言", "Language"),
            codes.Select(code => code == "" ? Labels.Translate("ui.LanguageMenu.system_default", "System default") : packs.Name(code)).ToArray(),
            Labels.Translate("ui.Preferences.restart_to_apply_language_changes_personal", "Restart to apply language changes. Personal YAML directory"),
            LanguagePacks.PersonalDirectory, Labels.GridView, T("preferences.disable_updates","不自动检查更新","Disable automatic update checks"))
        {
            SelectedLanguage = Math.Max(0,Array.IndexOf(codes,preferences.Language)),
            UseProxyMedia = preferences.UseProxyMedia,
            Audio = preferences.Audio,
            EnableGenerated = preferences.EnableGenerated,
            AutoProxy = preferences.AutoProxy,
            ResolutionIndex = PreviewChoices.Index(preferences.PreviewDivisor),
            UseDisplayProfile = preferences.UseDisplayProfile,
            DisplayProfilePath = preferences.DisplayProfilePath,
            CacheRoot = preferences.CacheRoot,
            GridEnabled = preferences.Grid, UpdatesDisabled = !preferences.CheckUpdates
        };
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var dialog = new Oak.Views.PreferencesView { DataContext = model };
        if (screen != null)
            dialog.Height = Math.Clamp(screen.WorkingArea.Height / screen.Scaling - 64, 320, 760);
        var size = dialog.ProxySize;
        size.ItemsSource = new[] { T("proxydialog.resolution.custom", "自定义尺寸", "Custom size"),
                T("proxydialog.resolution.half", "原始尺寸的 1/2", "Half"),
                T("proxydialog.resolution.quarter", "原始尺寸的 1/4", "Quarter"),
                T("proxydialog.resolution.eighth", "原始尺寸的 1/8", "Eighth") };
        size.SelectedIndex = Array.IndexOf(new[] { 1, 2, 4, 8 }, preferences.Divider);
        var w = dialog.ProxyWidth;
        var h = dialog.ProxyHeight;
        var crf = dialog.Quality;
        w.Value = preferences.Width;
        h.Value = preferences.Height;
        crf.Value = preferences.Crf;
        w.IsEnabled = h.IsEnabled = size.SelectedIndex == 0;
        size.SelectionChanged += (_, _) => w.IsEnabled = h.IsEnabled = size.SelectedIndex == 0;
        var keyboard = KeyboardPreferences();
        var devices = AudioPreferences();
        var save = dialog.ApplyButton;
        var error = dialog.ErrorMessage;
        var ai = AiPreferences(dialog, save, error);
        var depth = dialog.Depth;
        depth.ItemsSource = new[] { T("preferences.bit_depth.10bit", "10 位", "10-bit"),
            T("preferences.bit_depth.8bit", "8 位", "8-bit") };
        depth.SelectedIndex = WindowBackend.SdrOnly || preferences.DisplayBits == 8 ? 1 : 0;
        depth.IsEnabled = !WindowBackend.SdrOnly;
        bool canMap = WindowBackend.SdrOnly && DisplayPolicy.UseProfile(DisplayPolicy.Host, Quercus.DisplayProfile.WindowsAcm, true);
        var useIcc = dialog.UseIcc;
        useIcc.IsEnabled = canMap;
        useIcc.Content = canMap ? T("preferences.color.enable", "使用显示器 ICC 配置", "Use display ICC profile")
            : Labels.Translate("ui.Preferences.the_system_manages_display_color", "The system manages display color");
        var iccPath = dialog.ProfilePath;
        var browseIcc = dialog.BrowseIcc;
        browseIcc.IsEnabled = iccPath.IsEnabled = canMap && preferences.UseDisplayProfile;
        useIcc.IsCheckedChanged += (_, _) => browseIcc.IsEnabled = iccPath.IsEnabled = canMap && useIcc.IsChecked == true;
        dialog.DepthHelp.Text = WindowBackend.SdrOnly
            ? Labels.Translate("ui.Preferences.this_desktop_backend_only_supports_8", "This desktop backend only supports 8-bit SDR.")
            : Labels.Translate("ui.Preferences.10_bit_mode_follows_the_frame", "10-bit mode follows the frame and display. 8-bit compatibility mode maps HDR to SDR. Restart to apply.");
        var cacheRoot = dialog.CacheRoot;
        cacheRoot.PlaceholderText = OakPaths.Current.Cache;
        var browse = dialog.Browse;
        var snapshot = dialog.Snapshot;
        snapshot.Value = preferences.SnapshotSeconds;
        var transition = dialog.Transition;
        transition.Value = preferences.TransitionSeconds;
        var backend = dialog.Backend;
        backend.ItemsSource = new[] { "SQLite", "PostgreSQL" };
        backend.SelectedIndex = preferences.StartWithPostgres ? 1 : 0;
        var bookmark = dialog.Bookmark;
        bookmark.Text = preferences.PostgresBookmark;
        var service = dialog.Service;
        service.Text = preferences.LibraryService;
        bookmark.IsEnabled = service.IsEnabled = preferences.StartWithPostgres;
        backend.SelectionChanged += (_, _) => bookmark.IsEnabled = service.IsEnabled = backend.SelectedIndex == 1;
        dialog.Tabs.Items.Insert(2, keyboard.Tab);
        dialog.Tabs.Items.Insert(3, devices.Tab);
        dialog.Tabs.Items.Add(ai.Tab);
        dialog.Tabs.SelectedIndex = aiTab ? 7 : audioTab ? 3 : proxies ? 1 : 0;
        var cancel = dialog.Dismiss;
        browseIcc.Click += async (_, _) =>
        {
            try
            {
                using var file = (await dialog.StorageProvider.OpenFilePickerAsync(new()
                {
                    FileTypeFilter = [new FilePickerFileType("ICC") { Patterns = ["*.icc", "*.icm", "*.ICC", "*.ICM"] }]
                })).FirstOrDefault();
                if (file != null) iccPath.Text = file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        browse.Click += async (_, _) =>
        {
            try
            {
                using var folder = (await dialog.StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault();
                if (folder != null) cacheRoot.Text = folder.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => ai.Cancel();
        save.Click += (_, _) =>
        {
            try
            {
                // Read a numeric setting from the form.
                static int Read(NumericUpDown field) => field.Value is decimal n && decimal.Truncate(n) == n
                    ? (int)n : throw new ArgumentException(Labels.Translate("ui.Preferences.enter_whole_numbers", "Enter whole numbers"));
                var nextAi = ai.Draft();
                ai.Validate();
                var next = new EditorPreferences(codes[model.SelectedLanguage], Read(w), Read(h), 1 << size.SelectedIndex,
                    Read(crf), model.Audio, model.EnableGenerated, model.GridEnabled, preferences.Light,
                    devices.Output(), devices.Input(), !model.UpdatesDisabled,
                    WindowBackend.SdrOnly ? preferences.DisplayBits : depth.SelectedIndex == 1 ? 8 : 10,
                    model.UseProxyMedia, model.CacheRoot ?? "", Read(snapshot),
                    transition.Value ?? throw new ArgumentException(Labels.NoData),
                    model.UseDisplayProfile, model.DisplayProfilePath ?? "", backend.SelectedIndex == 1, bookmark.Text ?? "",
                    service.Text ?? "", preferences.LibraryUser, preferences.LibraryDatabase, preferences.LibraryUseService,
                    model.AutoProxy, PreviewChoices.Divisor(model.ResolutionIndex), preferences.SetupVersion, preferences.SkippedUpdate);
                if (canMap && next.UseDisplayProfile && next.DisplayProfilePath.Length != 0 &&
                    (next.DisplayProfilePath != preferences.DisplayProfilePath || !preferences.UseDisplayProfile))
                    Quercus.DisplayProfile.Open(next.DisplayProfilePath).Dispose();
                if (next.CacheRoot != preferences.CacheRoot) _ = next.CacheDirectory;
                next.Validate();
                var previous = preferences;
                var bindings = shortcutFile;
                void Activate()
                {
                    try
                    {
                        keyboard.Apply();
                        if (next.OutputDevice != previous.OutputDevice || next.InputDevice != previous.InputDevice)
                            transport.ResetDevices();
                        ApplyPreviewDefaults(next);
                        if (document != null) SetBrowser(next.Grid);
                        ai.Activate(nextAi);
                    }
                    catch
                    {
                        SetShortcuts(bindings);
                        ApplyPreviewDefaults(previous);
                        if (document != null) SetBrowser(previous.Grid);
                        throw;
                    }
                }
                if (App.Smoke) Activate();
                else PreferenceBatch.Publish(OakPaths.Current.Config, folder =>
                {
                    next.Save(Path.Combine(folder,Path.GetFileName(SettingsFile)));
                    keyboard.Stage(folder);
                    ai.Stage(folder,nextAi);
                }, Activate);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        _ = dialog.ShowDialog(this);
    }

    /// <summary>Apply the selected theme and update saved defaults.</summary>
    private void SetLightTheme(bool light)
    {
        var next = preferences with { Light = light };
        if (!App.Smoke) next.Save(SettingsFile);
        preferences = App.Defaults = next;
        Avalonia.Application.Current!.RequestedThemeVariant = light
            ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        foreach (var panel in new[] { left, center, right, lower }) panel.ApplyTheme();
        sourceViewer.ApplyTheme();
        sequenceViewer.ApplyTheme();
        timeline.RefreshRulerTheme();
        ApplyGraphTheme();
        ApplyAssistantTheme(light);
        meter.ApplyTheme();
        DrawBrowser();
    }

    /// <summary>Restore editor defaults during startup.</summary>
    internal static EditorPreferences ReadDefaults() => EditorPreferences.Read(SettingsFile);
}
