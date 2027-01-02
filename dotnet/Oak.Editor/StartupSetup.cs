using Oak.Application;
using Oak.Views;

internal static class PreviewChoices
{
    internal static string Label => Labels.Translate("setup.resolution", "Preview resolution");
    internal static string[] Options => [
        Labels.Translate("viewer.context.res_full", "Full"),
        Labels.Translate("viewer.context.res_half", "1/2"),
        Labels.Translate("viewer.context.res_quarter", "1/4")
    ];
    internal static int Index(int? value) => value switch { 1 => 0, 2 => 1, 4 => 2, _ => -1 };
    internal static int? Divisor(int index) => index is >= 0 and <= 2 ? 1 << index : null;
}

namespace Oak.Views
{
    public sealed partial class StartupSetupView : Avalonia.Controls.Window
    {
        public StartupSetupView() => InitializeComponent();
    }

    public sealed class StartupSetupModel(EditorPreferences current)
    {
        public string Title => Labels.Translate("setup.welcome", "Welcome to Oak");
        public string ResolutionLabel => PreviewChoices.Label;
        public string[] Resolutions => PreviewChoices.Options;
        public int ResolutionIndex { get; set; } = PreviewChoices.Index(current.PreviewDivisor ?? 2);
        public string PreviewHint => Labels.Chinese
            ? "播放卡顿时可试用 1/2 或 1/4 分辨率。剪辑 4K 多轨素材时可生成代理。预览分辨率不会自动改变，也不影响导出。"
            : "Try 1/2 or 1/4 for smoother playback and proxies for multitrack 4K. Preview resolution stays under your control and does not affect exports.";
        public string UseLabel => Labels.Translate("preferences.proxy.enable", "Use proxy media");
        public string GenerateLabel => Labels.Translate("avalonia.AutoProxy", "Generate proxies on import");
        public string EnableLabel => Labels.Translate("ui.Preferences.enable_newly_generated_proxies", "Enable newly generated proxies");
        public string ProxyHint => Labels.Translate("setup.proxy", "Proxies need extra disk space. You can change these options in Preferences.");
        public string Configure => Labels.Translate("setup.configure_ai", "Continue to AI setup");
        public string Later => Labels.Translate("setup.later", "Finish without AI setup");
        public bool UseProxy { get; set; } = current.UseProxyMedia;
        public bool Generate { get; set; } = current.AutoProxy;
        public bool Enable { get; set; } = current.EnableGenerated;
    }
}

internal sealed partial class Workspace
{
    internal async Task StartupSetup(bool force = false)
    {
        if (!force && !preferences.NeedsSetup) return;
        var model = new StartupSetupModel(preferences);
        var dialog = new StartupSetupView
        {
            DataContext = model, Background = Panels.Surface,
            MaxWidth = Math.Max(320, Bounds.Width - 40), MaxHeight = Math.Max(340, Bounds.Height - 40)
        };
        void Save(bool openAi)
        {
            try
            {
                if (PreviewChoices.Divisor(model.ResolutionIndex) is not int divisor)
                    throw new ArgumentException(PreviewChoices.Label);
                var next = preferences.CompleteSetup(divisor, model.UseProxy, model.Generate, model.Enable);
                if (App.Smoke) next.Validate();
                else next.Save(SettingsFile);
                ApplyPreviewDefaults(next);
                dialog.Close(openAi);
            }
            catch (Exception ex)
            {
                dialog.Error.Text = OperationError(ex);
                dialog.Error.IsVisible = true;
            }
        }
        dialog.Configure.Click += (_, _) => Save(true);
        dialog.Later.Click += (_, _) => Save(false);
        if (await dialog.ShowDialog<bool>(this) && IsVisible) await RunAssistantSetup();
    }
}
