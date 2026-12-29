using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Viewer
{
    private readonly TextBlock playbackHint = new()
    {
        IsVisible = false, Foreground = Brushes.White, Background = Brush.Parse("#354557"),
        Padding = new Thickness(8, 4), TextWrapping = TextWrapping.Wrap
    };
    private DispatcherTimer? playbackTimer;
    private long sampleStart;
    private PlaybackPressure pressure = new();
    private PlaybackSample recent;
    private bool hinted;
    private static string D(string key, string fallback) => Labels.Translate("diagnostics." + key, fallback);

    // Starting playback discards seeks, thumbnail requests and work since stop.
    // Only the active viewer drains the native counters, even with the panel open.
    private void MonitorPlayback(bool active)
    {
        playbackTimer?.Stop();
        playbackHint.IsVisible = false;
        if (!active)
        {
            if (hasVideo) ReadSample();
            return;
        }
        if (!hasVideo) return;
        if (playbackTimer == null)
        {
            playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            playbackTimer.Tick += (_, _) => SamplePlayback();
        }
        pressure = new();
        ReadSample();
        sampleStart = Stopwatch.GetTimestamp();
        playbackTimer.Start();
    }

    private void SamplePlayback()
    {
        if (transport.Active != this) return;
        double seconds = Stopwatch.GetElapsedTime(sampleStart).TotalSeconds;
        sampleStart = Stopwatch.GetTimestamp();
        var sample = ReadSample();
        if (hinted || !pressure.Observe(seconds, sample.Frames, sample.Microseconds,
            fpsReading?.FramesPerSecond, (double)rate.Numerator / rate.Denominator)) return;
        string proxy = recent.Media == PreviewMedia.Proxy ? "" : D("generate", "Generate or enable proxies in the Project panel.");
        string lower = divisor >= 4 ? "" : D("lower", "Lower the preview resolution in Playback.");
        if (proxy == "" && lower == "") return;
        hinted = true;
        playbackHint.Text = $"{D("slow", "Playback is falling behind with high decode load.")} {proxy} {lower}".Trim();
        playbackHint.IsVisible = true;
        DispatcherTimer.RunOnce(() => playbackHint.IsVisible = false, TimeSpan.FromSeconds(10));
    }

    private PlaybackSample ReadSample()
    {
        var sample = EngineLifetime.TakePlaybackSample();
        recent = sample with
        {
            Media = sample.Media == PreviewMedia.Unknown ? recent.Media : sample.Media,
            Decoders = string.IsNullOrEmpty(sample.Decoders) ? recent.Decoders : sample.Decoders,
            Device = string.IsNullOrEmpty(sample.Device) ? recent.Device : sample.Device
        };
        return sample;
    }

    internal string Diagnostics(long underruns)
    {
        if (transport.Active == null && Id != null && hasVideo) ReadSample();
        string media = recent.Media switch
        {
            PreviewMedia.Proxy => D("proxy", "Proxy"),
            PreviewMedia.Original => D("original", "Original"),
            PreviewMedia.Original | PreviewMedia.Proxy => D("mixed", "Original + proxy"),
            _ => "—"
        };
        string source = fpsReading?.Source == ViewerFpsSource.DeliveredFrames
            ? D("delivered", "Delivered FPS") : D("presented", "Presented FPS");
        string fps = fpsReading is { } reading ? $"{reading.FramesPerSecond:0.0}" : "—";
        return string.Join("\n\n",
            $"{D("decoder", "Decoder")}   {recent.Decoders ?? "—"}",
            $"{D("device", "Render device")}   {recent.Device ?? "—"}",
            $"{D("media", "Preview media")}   {media}   ·   1/{divisor}",
            $"{source}   {fps} / {(rate.Denominator > 0 ? (double)rate.Numerator / rate.Denominator : 0):0.##}",
            $"{D("audio", "Audio underrun (sample frames, session)")}   {underruns:N0}");
    }
}

internal sealed partial class Workspace
{
    private Window? playbackDiagnostics;
    private static string DiagnosticsTitle => Labels.Translate("diagnostics.title", "Playback diagnostics");

    private void ShowPlaybackDiagnostics()
    {
        if (playbackDiagnostics != null) { playbackDiagnostics.Activate(); return; }
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20) };
        var panel = new Window
        {
            Title = DiagnosticsTitle, Content = new ScrollViewer { Content = details },
            Width = 460, Height = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Panels.Surface
        };
        playbackDiagnostics = panel;
        var viewer = transport.Active ?? sequenceViewer;
        void Update()
        {
            viewer = transport.Active ?? viewer;
            details.Text = viewer.Diagnostics(transport.Underruns);
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Update();
        panel.Closed += (_, _) => { timer.Stop(); playbackDiagnostics = null; };
        Update();
        panel.Show(this);
        timer.Start();
    }
}
