using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;

internal sealed partial class Workspace
{
    private static string PreviewResolutionLabel => Labels.Translate("setup.resolution", "Preview resolution");

    private ComboBox PreviewResolutionPicker() => new()
    {
        Tag = "preview-resolution", HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[]
        {
            Labels.Translate("viewer.context.res_full", "Full"),
            Labels.Translate("viewer.context.res_half", "1/2"),
            Labels.Translate("viewer.context.res_quarter", "1/4")
        },
        SelectedIndex = Array.IndexOf(new[] { 1, 2, 4 }, preferences.PreviewDivisor)
    };

    // Run before opening a project so even the first preview and import use
    // the chosen policy. Closing without saving leaves setup pending.
    internal async Task StartupSetup()
    {
        if (!preferences.NeedsSetup) return;
        var dialog = new Window
        {
            Tag = "startup-setup", Title = Labels.Translate("setup.welcome", "Welcome to Oak"),
            Width = 540, MaxWidth = Math.Max(320, Bounds.Width - 40),
            SizeToContent = SizeToContent.Height, MaxHeight = Math.Max(340, Bounds.Height - 40),
            Background = Panels.Surface, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var resolution = PreviewResolutionPicker();
        var proxy = new CheckBox
        {
            Tag = "setup-proxy", Content = Labels.Translate("preferences.proxy.enable", "Use proxy media"),
            IsChecked = preferences.UseProxyMedia
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var configure = new Button
        {
            Tag = "setup-configure-ai", IsDefault = true,
            Content = Labels.Translate("setup.configure_ai", "Continue to AI setup")
        };
        var finish = new Button
        {
            Tag = "setup-finish-preview",
            Content = Labels.Translate("setup.later", "Finish without AI setup")
        };
        dialog.Content = new ScrollViewer
        {
            Margin = new Thickness(24),
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = PreviewResolutionLabel, FontSize = 18, FontWeight = FontWeight.SemiBold },
                    resolution,
                    new TextBlock { TextWrapping = TextWrapping.Wrap,
                        Text = Labels.Translate("setup.preview", "Lower resolutions improve playback without changing export quality.") },
                    proxy,
                    new TextBlock { TextWrapping = TextWrapping.Wrap,
                        Text = Labels.Translate("setup.proxy", "Generate and use proxies automatically when importing videos. Proxies take extra disk space. You can change these options in Preferences.") },
                    error,
                    new WrapPanel { Children = { configure, finish } }
                }
            }
        };
        void Save(bool openAi)
        {
            try
            {
                var next = preferences.CompleteSetup(1 << resolution.SelectedIndex, proxy.IsChecked == true);
                if (App.Smoke) next.Validate();
                else next.Save(SettingsFile);
                ApplyPreviewDefaults(next);
                dialog.Close(openAi);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }
        configure.Margin = new Thickness(0, 0, 8, 6);
        configure.Click += (_, _) => Save(true);
        finish.Click += (_, _) => Save(false);
        if (await dialog.ShowDialog<bool>(this)) await RunAssistantSetup();
    }
}
