using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;

internal sealed partial class Viewer
{
    private long presentationCount;
    internal long PresentationCount => Volatile.Read(ref presentationCount);
    private readonly ViewerPresentation fpsMeter = new();
    private readonly long fpsClock = Stopwatch.GetTimestamp();
    private readonly TextBlock fpsDisplay = new()
    {
        FontFamily = new FontFamily("Noto Sans Mono"),
        FontSize = 11,
        Foreground = Brushes.Silver,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
        TextAlignment = TextAlignment.Right,
        IsVisible = false
    };
    private ViewerFpsReading? fpsReading;
    private bool showFps;

    /// <summary>Expose the optional playback rate readout through the viewer context menu.</summary>
    private void AddPresentationFpsItems(ContextMenu menu)
    {
        string title = Labels.Translate("viewer.context.show_presented_fps",
            Labels.Chinese ? "显示呈现帧率" : "Show Presented FPS");
        var toggle = new MenuItem { Header = title, ToggleType = MenuItemToggleType.CheckBox };
        Avalonia.Automation.AutomationProperties.SetName(toggle, title);
        toggle.Click += (_, _) =>
        {
            showFps = toggle.IsChecked == true;
            ResetPresentationFps();
        };
        menu.Items.Add(new Separator());
        menu.Items.Add(toggle);
        UpdatePresentationFpsHeader();
    }

    /// <summary>Drop the previous run’s timing samples and its displayed rate together.</summary>
    private void ResetPresentationFps()
    {
        fpsMeter.Reset();
        fpsReading = null;
        UpdatePresentationFpsHeader();
    }

    /// <summary>Collect presentation and delivery observations only for the playing viewer with the readout
    /// enabled.</summary>
    private void SamplePresentationFps()
    {
        if (fixedGrid || !hasVideo || transport.Active != this) return;
        long deliveredTag = Volatile.Read(ref shown)?.Tag ?? 0;
        var reading = fpsMeter.Sample(Volatile.Read(ref presented), deliveredTag,
            Stopwatch.GetElapsedTime(fpsClock).TotalSeconds, PresentationCount);
        SampleDiagnostics(reading);
        if (!showFps || reading == fpsReading) return;
        fpsReading = reading;
        UpdatePresentationFpsHeader();
    }

    /// <summary>Distinguish delivery estimates from actual compositor feedback in the displayed
    /// rate.</summary>
    private void UpdatePresentationFpsHeader()
    {
        bool delivered = fpsReading?.Source == ViewerFpsSource.DeliveredFrames;
        string value = fpsReading is { } reading
            ? reading.FramesPerSecond.ToString("0.0", CultureInfo.CurrentCulture) : "—";
        fpsDisplay.Text = $"{value} FPS";
        fpsDisplay.IsVisible = showFps;
        string tip = delivered
            ? Labels.Translate("viewer.transport.delivered_fps_tip",
                Labels.Chinese ? "已交付 FPS（回退）：呈现反馈不可用时按交付帧测量"
                    : "Delivered FPS (fallback): measured from delivered frames when presentation feedback is unavailable")
            : Labels.Translate("viewer.transport.presented_fps_tip",
                Labels.Chinese ? "呈现 FPS：由呈现反馈实时测量"
                    : "Presented FPS: measured live from presentation feedback");
        ToolTip.SetTip(fpsDisplay, tip);
        Avalonia.Automation.AutomationProperties.SetName(fpsDisplay, tip);
    }
}
