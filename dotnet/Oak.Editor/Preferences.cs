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
        string T(string key, string zh, string en) => Labels.Translate(key, Local(zh, en));
        var packs = new LanguagePacks(App.Smoke ? [] : LanguagePacks.Directories(), preferences.Language);
        var codes = new[] { "" }.Concat(packs.Codes).ToArray();
        var language = new ComboBox
        {
            ItemsSource = codes.Select(code => code == "" ? Labels.Translate("ui.LanguageMenu.system_default", "System default") : packs.Name(code)).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(codes, preferences.Language))
        };
        var grid = new CheckBox { Content = Labels.GridView, IsChecked = preferences.Grid };
        var disableUpdates = new CheckBox { Content = T("preferences.disable_updates", "不自动检查更新", "Disable automatic update checks"),
            IsChecked = !preferences.CheckUpdates };
        var general = new StackPanel { Spacing = 10, Margin = new Thickness(12), Children = {
            Field(T("preferences.language", "语言", "Language"), language),
            new TextBlock { Text = Labels.Translate("ui.Preferences.restart_to_apply_language_changes_personal", "Restart to apply language changes. Personal YAML directory") },
            new SelectableTextBlock { Text = LanguagePacks.PersonalDirectory, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            grid, disableUpdates } };
        var size = new ComboBox
        {
            ItemsSource = new[] { T("proxydialog.resolution.custom", "自定义尺寸", "Custom size"),
                T("proxydialog.resolution.half", "原始尺寸的 1/2", "Half"),
                T("proxydialog.resolution.quarter", "原始尺寸的 1/4", "Quarter"),
                T("proxydialog.resolution.eighth", "原始尺寸的 1/8", "Eighth") },
            SelectedIndex = Array.IndexOf(new[] { 1, 2, 4, 8 }, preferences.Divider)
        };
        static NumericUpDown Number(int value, int min, int max, int step) => new()
            { Minimum = min, Maximum = max, Value = value, Increment = step, Width = 135, FormatString = "0" };
        var w = Number(preferences.Width, 16, 8192, 2);
        var h = Number(preferences.Height, 16, 8192, 2);
        var crf = Number(preferences.Crf, 0, 51, 1);
        w.IsEnabled = h.IsEnabled = size.SelectedIndex == 0;
        size.SelectionChanged += (_, _) => w.IsEnabled = h.IsEnabled = size.SelectedIndex == 0;
        var audio = new CheckBox { Content = Labels.Translate("ui.Preferences.include_audio", "Include audio"), IsChecked = preferences.Audio };
        var autoProxy = new CheckBox { Content = Labels.Translate("avalonia.AutoProxy", "Generate proxies on import"), IsChecked = preferences.AutoProxy };
        var use = new CheckBox { Content = Labels.Translate("ui.Preferences.enable_newly_generated_proxies", "Enable newly generated proxies"), IsChecked = preferences.EnableGenerated };
        var previewProxy = new CheckBox { Content = T("preferences.proxy.enable", "使用代理媒体", "Use proxy media"),
            IsChecked = preferences.UseProxyMedia };
        var proxy = new StackPanel { Spacing = 8, Margin = new Thickness(12), Children = {
            previewProxy,
            Field(T("proxydialog.resolution", "代理分辨率", "Proxy resolution"), size),
            Row(Field(T("proxydialog.width", "宽度", "Width"), w), Field(T("proxydialog.height", "高度", "Height"), h)),
            Field(T("proxydialog.crf", "质量 CRF", "CRF"), crf), audio, use, autoProxy,
            new TextBlock { Text = Labels.Translate("ui.Preferences.applies_to_future_proxies_custom_dimensions", "Applies to future proxies. Custom dimensions must be even.") } } };
        var keyboard = KeyboardPreferences();
        var devices = AudioPreferences();
        var save = new Button { Content = Labels.Apply };
        // Keep the AI limits visible where possible, leaving room for window decorations on scaled displays.
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var height = screen == null ? 500 : Math.Clamp(screen.WorkingArea.Height / screen.Scaling - 64, 320, 760);
        var dialog = new Window { Width = 550, Height = height, Title = T("preferences.title", "偏好设置", "Preferences"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var ai = AiPreferences(dialog, save, error);
        var depth = new ComboBox { Tag = "display-depth",
            ItemsSource = new[] { T("preferences.bit_depth.10bit", "10 位", "10-bit"),
                T("preferences.bit_depth.8bit", "8 位", "8-bit") },
            SelectedIndex = WindowBackend.SdrOnly || preferences.DisplayBits == 8 ? 1 : 0,
            IsEnabled = !WindowBackend.SdrOnly };
        bool canMap = WindowBackend.SdrOnly && DisplayPolicy.UseProfile(DisplayPolicy.Host, Quercus.DisplayProfile.WindowsAcm, true);
        var useIcc = new CheckBox { IsChecked = preferences.UseDisplayProfile, IsEnabled = canMap,
            Content = canMap ? T("preferences.color.enable", "使用显示器 ICC 配置", "Use display ICC profile")
                : Labels.Translate("ui.Preferences.the_system_manages_display_color", "The system manages display color") };
        var iccPath = new TextBox { Text = preferences.DisplayProfilePath,
            PlaceholderText = Labels.Translate("ui.Preferences.leave_blank_for_the_current_monitor", "Leave blank for the current monitor profile"),
            IsEnabled = canMap && preferences.UseDisplayProfile };
        var browseIcc = new Button { Content = T("preferences.color.browse", "浏览…", "Browse…"),
            IsEnabled = iccPath.IsEnabled };
        useIcc.IsCheckedChanged += (_, _) => browseIcc.IsEnabled = iccPath.IsEnabled = canMap && useIcc.IsChecked == true;
        var resolution = PreviewResolutionPicker();
        var render = new TabItem { Header = T("preferences.section.render", "渲染", "Rendering"),
            Content = new StackPanel { Spacing = 10, Margin = new Thickness(12), Children = {
                Field(PreviewResolutionLabel, resolution),
                useIcc, Field(T("preferences.color.custom", "自定义 ICC 配置", "Custom ICC profile"), iccPath), browseIcc,
                Field(T("preferences.bit_depth.label", "显示位深", "Display bit depth"), depth),
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = WindowBackend.SdrOnly
                    ? Labels.Translate("ui.Preferences.this_desktop_backend_only_supports_8", "This desktop backend only supports 8-bit SDR.")
                    : Labels.Translate("ui.Preferences.10_bit_mode_follows_the_frame", "10-bit mode follows the frame and display. 8-bit compatibility mode maps HDR to SDR. Restart to apply.") }
            } } };
        var cacheRoot = new TextBox { Text = preferences.CacheRoot, PlaceholderText = OakPaths.Current.Cache };
        var browse = new Button { Content = T("preferences.cache.browse", "浏览", "Browse") };
        var cache = new TabItem { Header = T("preferences.section.cache", "缓存", "Cache"),
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 10, Children = {
                Field(T("preferences.cache.dir", "磁盘缓存目录", "Disk cache directory"), cacheRoot), browse,
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = Labels.Translate("ui.Preferences.for_new_proxies_and_sequence_previews", "For new proxies and sequence previews. Clear to restore the default. Project cache settings take precedence.") }
            } } };
        var snapshot = Number(preferences.SnapshotSeconds, 0, 86400, 10);
        var transition = new NumericUpDown { Width = 135, Minimum = 0, Maximum = 60, Increment = 0.5m,
            Value = preferences.TransitionSeconds, FormatString = "0.0##" };
        var backend = new ComboBox { Tag = "library-backend", ItemsSource = new[] { "SQLite", "PostgreSQL" },
            SelectedIndex = preferences.StartWithPostgres ? 1 : 0 };
        var bookmark = new TextBox { Tag = "pg-bookmark", Text = preferences.PostgresBookmark,
            IsEnabled = preferences.StartWithPostgres, PlaceholderText = "postgresql://user@host/database" };
        var service = new TextBox { Tag = "pg-service-bookmark", Text = preferences.LibraryService,
            IsEnabled = preferences.StartWithPostgres, PlaceholderText = "https://library.example.com" };
        backend.SelectionChanged += (_, _) => bookmark.IsEnabled = service.IsEnabled = backend.SelectedIndex == 1;
        var project = new TabItem { Header = T("preferences.section.project", "项目", "Project"),
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 10, Children = {
                Field(T("preferences.storage.backend", "项目库后端", "Library storage backend"), backend),
                Field(T("preferences.storage.service_url", "管理服务地址", "Management service address"), service),
                Field(T("preferences.storage.pg_url", "PostgreSQL 地址", "PostgreSQL address"), bookmark),
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = Labels.Translate("ui.Preferences.applies_at_next_launch_optionally_save", "Applies at next launch. Optionally save an address without a password.") },
                Field(T("preferences.transition.default", "默认转场时长（秒）", "Default transition length in seconds"), transition),
                Field(T("preferences.snapshot.interval", "项目库快照间隔（秒）", "Library snapshot interval in seconds"), snapshot),
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = Labels.Translate("ui.Preferences.zero_takes_a_snapshot_on_every", "Zero takes a snapshot on every changed library save. Autosave still runs every 20 seconds.") }
            } } };
        var tabs = new TabControl { Tag = "preferences-tabs", Items = {
            new TabItem { Header = T("preferences.section.general", "常规", "General"), Content = general },
            new TabItem { Header = T("preferences.section.proxy", "代理", "Proxy"), Content = proxy }, keyboard.Tab, devices.Tab, render, cache, project, ai.Tab },
            SelectedIndex = aiTab ? 7 : audioTab ? 3 : proxies ? 1 : 0 };
        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true };
        var footer = new StackPanel { Spacing = 8, Children = { error, Row(save, cancel) } };
        DockPanel.SetDock(footer, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(12),
            Children = { footer, new ScrollViewer { Content = tabs } } };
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
                static int Read(NumericUpDown field) => field.Value is decimal n && decimal.Truncate(n) == n
                    ? (int)n : throw new ArgumentException(Labels.Translate("ui.Preferences.enter_whole_numbers", "Enter whole numbers"));
                var nextAi = ai.Draft();
                ai.Validate();
                var next = new EditorPreferences(codes[language.SelectedIndex], Read(w), Read(h), 1 << size.SelectedIndex,
                    Read(crf), audio.IsChecked == true, use.IsChecked == true, grid.IsChecked == true, preferences.Light,
                    devices.Output(), devices.Input(), disableUpdates.IsChecked != true,
                    WindowBackend.SdrOnly ? preferences.DisplayBits : depth.SelectedIndex == 1 ? 8 : 10,
                    previewProxy.IsChecked == true, cacheRoot.Text ?? "", Read(snapshot),
                    transition.Value ?? throw new ArgumentException(Labels.NoData),
                    useIcc.IsChecked == true, iccPath.Text ?? "", backend.SelectedIndex == 1, bookmark.Text ?? "",
                    service.Text ?? "", preferences.LibraryUser, preferences.LibraryDatabase, preferences.LibraryUseService,
                    autoProxy.IsChecked == true, 1 << resolution.SelectedIndex, preferences.SetupVersion, preferences.SkippedUpdate);
                if (canMap && next.UseDisplayProfile && next.DisplayProfilePath.Length != 0 &&
                    (next.DisplayProfilePath != preferences.DisplayProfilePath || !preferences.UseDisplayProfile))
                    Quercus.DisplayProfile.Open(next.DisplayProfilePath).Dispose();
                if (next.CacheRoot != preferences.CacheRoot) _ = next.CacheDirectory;
                if (App.Smoke) next.Validate();
                else next.Save(SettingsFile);
                ai.Save(nextAi);
                keyboard.Apply();
                if (next.OutputDevice != preferences.OutputDevice || next.InputDevice != preferences.InputDevice)
                    transport.ResetDevices();
                bool languageChanged = !string.Equals(next.Language, preferences.Language, StringComparison.OrdinalIgnoreCase);
                ApplyPreviewDefaults(next);
                if (document != null) SetBrowser(next.Grid);
                dialog.Close();
                if (languageChanged) ShowLanguageRestart(next.Language);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        _ = dialog.ShowDialog(this);
    }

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

    internal static EditorPreferences ReadDefaults() => EditorPreferences.Read(SettingsFile);
}
