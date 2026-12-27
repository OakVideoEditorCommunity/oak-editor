using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

internal sealed class StartupRecoveryWindow : Oak.Views.StartupRecoveryView
{
    /// <summary>Translate recovery window text.</summary>
    private static string Text(string key, string chinese, string english) =>
        Labels.Translate(key, Labels.Chinese ? chinese : english);

    /// <summary>Offer alternative plug-in modes after a startup failure.</summary>
    internal StartupRecoveryWindow(bool workerFailed, string logDirectory, Action<bool> restart)
    {
        ArgumentNullException.ThrowIfNull(restart);

        Title = Text("startup.recovery.title", "Oak 启动恢复", "Oak Startup Recovery");
        Background = Panels.Surface;
        Foreground = Heading.Foreground = Explanation.Foreground = LogCaption.Foreground = Panels.Text;
        Notes.Background = LogBackground.Background = Panels.Control;
        WorkerNote.Foreground = SafeModeNote.Foreground = LogPath.Foreground = Panels.Muted;
        safeMode.Background = Panels.Primary;
        safeMode.Foreground = Panels.PrimaryText;
        worker.IsEnabled = !workerFailed;
        Heading.Text = Text("startup.recovery.heading", "重新启动 Oak", "Restart Oak");
        Explanation.Text = workerFailed
                ? Text("startup.recovery.worker_failed",
                    "Oak 在进程外模式启动期间意外退出。建议使用安全模式。",
                    "Oak closed during startup in worker mode. Safe mode is recommended.")
                : Text("startup.recovery.description",
                    "Oak 在启动期间意外关闭。请选择如何重新启动。",
                    "Oak closed unexpectedly during startup. Choose how to restart.");
        WorkerNote.Text = Text("startup.recovery.worker_note",
                "进程外模式仅隔离 OpenFX 渲染。编辑器仍会扫描并加载插件。",
                "Worker mode isolates rendering only. Oak still scans and loads OpenFX plugins.");
        SafeModeNote.Text = Text("startup.recovery.safe_mode_note",
                "安全模式会完全跳过 OpenFX 插件，不会更改你的项目或媒体。",
                "Safe mode skips OpenFX plugins entirely. Your projects and media are left unchanged.");
        LogCaption.Text = Text("startup.recovery.log_directory", "日志目录", "Log directory");
        LogPath.Text = logDirectory;
        worker.Content = Text("startup.recovery.restart_worker", "进程外模式", "Worker mode");
        safeMode.Content = Text("startup.recovery.safe_mode", "安全模式（跳过 OFX）", "Safe mode (skip OFX)");
        exit.Content = Text("startup.recovery.exit", "退出", "Exit");
        if (workerFailed)
            ToolTip.SetTip(worker, Text("startup.recovery.worker_unavailable",
                "进程外模式启动失败，请使用安全模式。",
                "Worker mode failed to start. Use safe mode instead."));

        // Restart under the chosen diagnostic mode.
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

        Opened += (_, _) => safeMode.Focus();
    }
}
