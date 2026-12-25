using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

internal sealed class StartupRecoveryWindow : Window
{
    private static string Text(string key, string chinese, string english) =>
        Labels.Translate(key, Labels.Chinese ? chinese : english);

    internal StartupRecoveryWindow(bool workerFailed, string logDirectory, Action<bool> restart)
    {
        ArgumentNullException.ThrowIfNull(restart);

        Title = Text("startup.recovery.title", "Oak 启动恢复", "Oak Startup Recovery");
        Width = 540;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Panels.Surface;
        Foreground = Panels.Text;

        var heading = new TextBlock
        {
            Text = Text("startup.recovery.heading", "重新启动 Oak", "Restart Oak"),
            FontSize = 22,
            FontWeight = FontWeight.SemiBold,
            Foreground = Panels.Text
        };
        var explanation = new TextBlock
        {
            Text = workerFailed
                ? Text("startup.recovery.worker_failed",
                    "Oak 在进程外模式启动期间意外退出。建议使用安全模式。",
                    "Oak closed during startup in worker mode. Safe mode is recommended.")
                : Text("startup.recovery.description",
                    "Oak 在启动期间意外关闭。请选择如何重新启动。",
                    "Oak closed unexpectedly during startup. Choose how to restart."),
            Foreground = Panels.Text,
            TextWrapping = TextWrapping.Wrap
        };
        var workerNote = new TextBlock
        {
            Text = Text("startup.recovery.worker_note",
                "进程外模式仅隔离 OpenFX 渲染。编辑器仍会扫描并加载插件。",
                "Worker mode isolates rendering only. Oak still scans and loads OpenFX plugins."),
            Foreground = Panels.Muted,
            TextWrapping = TextWrapping.Wrap
        };
        var safeModeNote = new TextBlock
        {
            Text = Text("startup.recovery.safe_mode_note",
                "安全模式会完全跳过 OpenFX 插件，不会更改你的项目或媒体。",
                "Safe mode skips OpenFX plugins entirely. Your projects and media are left unchanged."),
            Foreground = Panels.Muted,
            TextWrapping = TextWrapping.Wrap
        };
        var logCaption = new TextBlock
        {
            Text = Text("startup.recovery.log_directory", "日志目录", "Log directory"),
            FontWeight = FontWeight.SemiBold,
            Foreground = Panels.Text
        };
        var logPath = new SelectableTextBlock
        {
            Name = "log-directory",
            Text = logDirectory,
            Foreground = Panels.Muted,
            TextWrapping = TextWrapping.Wrap
        };
        var error = new TextBlock
        {
            Name = "startup-recovery-error",
            Foreground = Brushes.Salmon,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var worker = new Button
        {
            Name = "restart-worker",
            Content = Text("startup.recovery.restart_worker", "进程外模式", "Worker mode"),
            IsEnabled = !workerFailed,
            MinWidth = 142,
            Padding = new Thickness(12, 7),
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        var safeMode = new Button
        {
            Name = "restart-safe-mode",
            Content = Text("startup.recovery.safe_mode", "安全模式（跳过 OFX）", "Safe mode (skip OFX)"),
            IsDefault = true,
            MinWidth = 156,
            Padding = new Thickness(12, 7),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Panels.Primary,
            Foreground = Panels.PrimaryText,
            BorderThickness = new Thickness(0)
        };
        var exit = new Button
        {
            Name = "exit",
            Content = Text("startup.recovery.exit", "退出", "Exit"),
            IsCancel = true,
            MinWidth = 72,
            Padding = new Thickness(12, 7),
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        if (workerFailed)
            ToolTip.SetTip(worker, Text("startup.recovery.worker_unavailable",
                "进程外模式启动失败，请使用安全模式。",
                "Worker mode failed to start. Use safe mode instead."));

        void Restart(bool useSafeMode)
        {
            error.Text = "";
            error.IsVisible = false;
            try
            {
                restart(useSafeMode);
                Close();
            }
            catch (Exception exception)
            {
                error.Text = exception.Message;
                error.IsVisible = true;
            }
        }

        worker.Click += (_, _) => Restart(false);
        safeMode.Click += (_, _) => Restart(true);
        exit.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 14,
            Children =
            {
                heading,
                explanation,
                new Border
                {
                    Background = Panels.Control,
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(14),
                    Child = new StackPanel
                    {
                        Spacing = 8,
                        Children = { workerNote, safeModeNote }
                    }
                },
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        logCaption,
                        new Border
                        {
                            Background = Panels.Control,
                            CornerRadius = new CornerRadius(5),
                            Padding = new Thickness(10, 8),
                            Child = logPath
                        }
                    }
                },
                error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { exit, worker, safeMode }
                }
            }
        };

        Opened += (_, _) => safeMode.Focus();
    }
}
