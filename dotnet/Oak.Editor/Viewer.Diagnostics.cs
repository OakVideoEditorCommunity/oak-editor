using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Oak.Application;
using Oak.Views;
using Quercus;

internal sealed partial class Viewer
{
    private static string DiagnosticLabel(string key, string fallback) => Labels.Translate("viewer.diagnostics." + key, fallback);
    private static string DiagnosticTitle => DiagnosticLabel("title", "Playback diagnostics");
    private readonly Button diagnosticHint = new()
    {
        IsVisible = false, MinHeight = 0, Padding = new Thickness(5, 1), FontSize = 11,
        Content = DiagnosticLabel("hint", "Slow playback · Tips")
    };
    private PlaybackDiagnostics? diagnostics;
    private readonly PlaybackPressure pressure = new();
    private readonly ulong[] decodeStart = new ulong[6], decoded = new ulong[6];
    private long audioStart, audioLost;
    private double nextDiagnosticSample;
    private readonly Queue<double> recentFps = new();
    private ViewerFpsReading? measured;
    private string adapter = "";
    private (ulong Id, bool Enabled, int Total, int Ready, int Active, int Missing) proxyReport;

    internal void DescribeProxies(ulong id, bool enabled, IEnumerable<ProxyStatus> sources)
    {
        int total = 0, ready = 0, active = 0, missing = 0;
        foreach (var source in sources)
        {
            if (!source.CanGenerate && source.State != ProxyState.Ready) continue;
            total++;
            if (source.State == ProxyState.Ready && File.Exists(source.Path))
            {
                ready++;
                if (enabled && source.Enabled) active++;
            }
            else if (source.State != ProxyState.Generating) missing++;
        }
        proxyReport = (id, enabled, total, ready, active, missing);
    }

    internal MenuItem DiagnosticsItem()
    {
        var item = new MenuItem { Header = DiagnosticTitle + "…" };
        item.Click += (_, _) => ShowDiagnostics();
        return item;
    }

    internal void ShowDiagnostics()
    {
        if (diagnostics != null) { diagnostics.Activate(); return; }
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var panel = diagnostics = new PlaybackDiagnostics
        {
            Title = DiagnosticTitle + " · " + Avalonia.Automation.AutomationProperties.GetName(this)
        };
        panel.Closed += (_, _) => diagnostics = null;
        panel.ResetSamples.Content = Labels.Chinese ? "重置统计" : "Reset statistics";
        panel.ResetSamples.Click += (_, _) => ResetDiagnostics();
        panel.CopyReport.Content = DiagnosticLabel("copy", "Copy report");
        panel.CopyReport.Click += async (_, _) =>
        {
            if (panel.Clipboard is not { } clipboard) return;
            try { await clipboard.SetTextAsync($"{panel.RateLine.Text}\n{panel.Details.Text}\n{panel.Advice.Text}"); }
            catch (Exception error) { report(error.Message); }
        };
        RefreshDiagnostics();
        panel.Show(owner);
    }

    private void ResetDiagnostics()
    {
        if (fixedGrid) return;
        pressure.Reset();
        diagnosticHint.IsVisible = false;
        measured = null;
        recentFps.Clear();
        audioLost = 0;
        nextDiagnosticSample = 0;
        Array.Clear(decoded);
        if (transport.Active == this) CaptureBaseline();
        RefreshDiagnostics();
    }

    private void CaptureBaseline()
    {
        audioStart = transport.Underruns;
        for (uint i = 0; i < decoded.Length; i++) decodeStart[i] = EngineLifetime.DecodedFrames(i);
    }

    private void DiagnosticsPlaying(bool active)
    {
        if (fixedGrid) return;
        if (active) ResetDiagnostics();
        else
        {
            diagnosticHint.IsVisible = false;
            ReadCounters();
            RefreshDiagnostics();
        }
    }

    private void ReadCounters()
    {
        audioLost = Math.Max(0, transport.Underruns - audioStart);
        for (uint i = 0; i < decoded.Length; i++) decoded[i] = EngineLifetime.DecodedFrames(i) - decodeStart[i];
    }

    private double TargetFps => (double)rate.Numerator / rate.Denominator;

    private void SampleDiagnostics(ViewerFpsReading? reading)
    {
        double now = Stopwatch.GetElapsedTime(fpsClock).TotalSeconds;
        if (now < nextDiagnosticSample) return;
        nextDiagnosticSample = now + .5;
        measured = reading;
        if (reading is {} sample)
        {
            recentFps.Enqueue(sample.FramesPerSecond);
            if (recentFps.Count > 20) recentFps.Dequeue();
        }
        pressure.Observe(now, TargetFps, reading);
        diagnosticHint.IsVisible = pressure.Slow && (divisor < 4 || ProxyAdviceAvailable);
        if (diagnostics == null) return;
        ReadCounters();
        RefreshDiagnostics();
    }

    private bool ProxyAdviceAvailable => Id == proxyReport.Id &&
        (proxyReport.Missing > 0 || proxyReport.Ready > proxyReport.Active);

    private void RefreshDiagnostics()
    {
        if (diagnostics is not { } panel) return;
        if (Id == null || !hasVideo)
        {
            panel.RateLine.Text = DiagnosticLabel("empty", "Select a video or sequence");
            panel.Details.Text = panel.Advice.Text = "";
            panel.AdviceBox.IsVisible = false;
            return;
        }
        if (adapter.Length == 0) adapter = EngineLifetime.RenderAdapter();
        string state = transport.Active == this ? DiagnosticLabel("live", "Live") :
            DiagnosticLabel("paused", "Stopped");
        string source = measured?.Source == ViewerFpsSource.DeliveredFrames
            ? DiagnosticLabel("delivered", "Delivered (estimate)") : DiagnosticLabel("presented", "Presented");
        string fps = measured?.FramesPerSecond.ToString("0.0") ?? "—";
        panel.RateLine.Text = $"{state}   ·   {source} {fps} / {TargetFps:0.##} FPS";
        string[] kinds = [DiagnosticLabel("software", "Software"), "NVDEC", "VAAPI", "VideoToolbox", "D3D11VA",
            DiagnosticLabel("hardware", "Other hardware")];
        string decode = string.Join(" · ", kinds.Select((name, i) => decoded[i] > 0 ? $"{name} × {decoded[i]}" : null)
            .Where(s => s != null));
        if (decode.Length == 0) decode = DiagnosticLabel("none", "No new frames observed (possibly cached)");
        var p = proxyReport;
        string proxies = Id != p.Id || p.Total == 0 ? "—" :
            $"{(p.Enabled ? DiagnosticLabel("on", "On") : DiagnosticLabel("off", "Off"))} · {p.Active}/{p.Total} ({DiagnosticLabel("ready", "ready")} {p.Ready})";
        string audio = hasAudio ? $"{audioLost / 48d:0.0} ms" : "—";
        panel.Details.Text = string.Join("\n",
            $"{DiagnosticLabel("preview", "Preview")}   {inputWidth} × {inputHeight} → {width} × {height}  (1/{divisor})",
            $"GPU   {(adapter.Length == 0 ? "—" : adapter)}",
            $"{DiagnosticLabel("proxy", "Proxies enabled / video sources")}   {proxies}",
            $"{DiagnosticLabel("decode", "FFmpeg · process frames this run")}   {decode}",
            $"{DiagnosticLabel("audio", "Audio underrun")}   {audio}");
        if (recentFps.Count > 1)
        {
            var trend = string.Concat(recentFps.Select(f => "▁▂▃▄▅▆▇█"[(int)Math.Clamp(Math.Round(7*f/Math.Max(1,TargetFps)),0,7)]));
            panel.Details.Text += $"\nFPS · {recentFps.Count*.5:0.#} s   {trend}   {recentFps.Min():0.#} – {recentFps.Max():0.#}";
        }
        var advice = new List<string>();
        if (pressure.Slow)
        {
            if (ProxyAdviceAvailable && p.Missing > 0)
                advice.Add(DiagnosticLabel("generate", "Right-click videos in Project to generate or link proxies."));
            if (ProxyAdviceAvailable && (!p.Enabled || p.Ready > p.Active))
                advice.Add(DiagnosticLabel("enable", "Check Use Proxy Media and individual clip proxy settings."));
            if (divisor < 4)
                advice.Add(DiagnosticLabel("lower", "For smoother playback, right-click the viewer and choose a lower Display Resolution.") + $" (1/{divisor * 2})");
        }
        panel.Advice.Text = string.Join("\n", advice);
        panel.AdviceBox.IsVisible = advice.Count > 0;
    }
}
