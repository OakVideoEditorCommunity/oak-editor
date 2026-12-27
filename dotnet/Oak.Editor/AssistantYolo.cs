using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

internal sealed partial class Workspace
{
    private readonly CheckBox assistantYolo = new() { IsChecked = false, IsThreeState = false };
    private bool yoloEnabled, yoloPrompting, yoloSyncing;

    /// <summary>Per-workspace YOLO state; true only after the warning dialog is explicitly accepted.</summary>
    private bool YoloEnabled => yoloEnabled;

    /// <summary>Configures the non-persistent YOLO toggle once when the assistant panel is built.</summary>
    private void ConfigureAssistantYolo()
    {
        string label = Labels.Translate("assistant.yolo.label", Local("YOLO（跳过确认）", "YOLO (skip confirmations)"));
        assistantYolo.Tag = "assistant-yolo";
        assistantYolo.Content = label;
        assistantYolo.IsChecked = false;
        yoloEnabled = false;
        AutomationProperties.SetName(assistantYolo, label);
        ToolTip.SetTip(assistantYolo, Labels.Translate("assistant.yolo.tooltip", Local(
            "启用后不再请求权限和生成确认，可随时取消勾选立即关闭。",
            "Skip permission and generation confirmations while enabled; uncheck to turn off immediately.")));
        assistantYolo.IsCheckedChanged += OnAssistantYoloCheckedChanged;
    }

    /// <summary>Confirm entry into automatic approval while allowing immediate opt-out.</summary>
    private async void OnAssistantYoloCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (yoloSyncing) return;
        if (assistantYolo.IsChecked != true)
        {
            // Turning off never prompts, including while an AI run is active.
            yoloEnabled = false;
            return;
        }
        if (yoloPrompting || windowClosed)
        {
            SetAssistantYoloChecked(false);
            return;
        }
        yoloPrompting = true;
        bool enabled = false;
        try { enabled = await ConfirmAssistantYolo(); }
        catch { enabled = false; }
        finally { yoloPrompting = false; }
        if (assistantYolo.IsChecked != true) enabled = false;
        yoloEnabled = enabled;
        SetAssistantYoloChecked(enabled);
    }

    /// <summary>Explain skipped permission prompts and potential third-party charges.</summary>
    private async Task<bool> ConfirmAssistantYolo()
    {
        var enable = new Button
        {
            Tag = "yolo-enable", Content = Labels.Translate("assistant.yolo.enable", Local("启用 YOLO", "Enable YOLO")), IsDefault = true
        };
        var cancel = new Button
        {
            Tag = "yolo-cancel", Content = Labels.Translate("assistant.yolo.cancel", Local("取消", "Cancel")), IsCancel = true
        };
        AutomationProperties.SetName(enable, enable.Content as string ?? "");
        AutomationProperties.SetName(cancel, cancel.Content as string ?? "");
        var body = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = "You Only Live Once!", FontSize = 18, FontWeight = FontWeight.SemiBold,
                    Foreground = Panels.Text, TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = Labels.Translate("assistant.yolo.warning.permissions", Local("权限请求和可能产生费用的第三方服务将不再请求确认",
                        "Permission requests and third-party services that may incur charges will no longer request confirmation.")),
                    Foreground = Panels.Text, TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = Labels.Translate("assistant.yolo.warning.trust", Local("AI 可能会直接修改当前项目并向第三方服务发送素材。请仅在信任当前任务时启用。",
                        "AI may directly edit the current project and send material to third-party services. Enable this only when you trust the current task.")),
                    Foreground = Panels.Text, TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = Labels.Translate("assistant.yolo.note.off", Local("取消、关闭窗口或按 Esc 都会保持关闭；随时取消勾选可立即关闭。",
                        "Cancel, closing the window or Esc leaves it off; uncheck at any time to turn it off immediately.")),
                    Foreground = Panels.Muted, TextWrapping = TextWrapping.Wrap
                },
                Row(enable, cancel)
            }
        };
        var title = Labels.Translate("assistant.yolo.title", Local("启用 YOLO 模式", "Enable YOLO mode"));
        var dialog = new Oak.Views.AssistantYoloView { DataContext = new Oak.Views.DialogHeading(title), Tag = "assistant-yolo-warning", MaxHeight = Math.Max(320, Bounds.Height - 40), Background = Panels.Surface };
        dialog.Scroller.Content = body;
        AutomationProperties.SetName(dialog, title);
        bool accepted = false;
        enable.Click += (_, _) => { accepted = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        await dialog.ShowDialog(this);
        return accepted;
    }

    /// <summary>Update the checkbox without recursively reopening the warning.</summary>
    private void SetAssistantYoloChecked(bool value)
    {
        yoloSyncing = true;
        try { assistantYolo.IsChecked = value; }
        finally { yoloSyncing = false; }
    }
}
