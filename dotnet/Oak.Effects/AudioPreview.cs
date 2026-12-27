using Avalonia.Threading;
using Quercus;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace OakEffects;

// The SDK output is process-wide and thread-affine. Decode and deliver on
// one worker. Serialize restarts so two play commands never own it together.
internal sealed class AudioPreview : IDisposable
{
    readonly CancellationTokenSource stop = new();
    const int Rate = 48000;
    volatile bool stopped;
    long consumed;
    public double Seconds => Interlocked.Read(ref consumed) / (double)Rate;
    public void Dispose() { stopped = true; stop.Cancel(); }

    internal static bool Audible(JsonNode scene) => scene["layers"]!.AsArray().Any(l =>
        l!["enabled"]?.GetValue<bool>() != false && l["audio"]?["mute"]?.GetValue<bool>() != true &&
        l["source"] is JsonObject src && (src["comp"] is { } child ? Audible(child) :
            l["audio"] != null && (src["media"] != null || src["audio"] != null)));

    public AudioPreview(Editor vm, Action<string> error)
    {
        string json = vm.Json;
        byte[] files = vm.Bindings;
        long low = (long)Math.Round(vm.LoopStart / vm.Fps * Rate);
        long first = Math.Max(0, (long)Math.Round(vm.Frame / vm.Fps * Rate) - low);
        long duration = Math.Max(1, (long)Math.Round(vm.LoopEnd / vm.Fps * Rate) - low);
        var thread = new Thread(() =>
        {
            try
            {
                using var lease = new PreviewDevice(stop.Token);
                if (stopped) return;
                using var player = Editor.Player(json, files);
                var output = lease.Device;
                float[] samples = new float[1920];
                var stall = Stopwatch.StartNew();
                long sent = 0, last = 0;
                while (!stopped)
                {
                    var queued = output.QueuedFrames;
                    long played = sent - queued;
                    if (played > last)
                    {
                        last = played;
                        stall.Restart();
                    }
                    Interlocked.Exchange(ref consumed, played);
                    if (queued >= 3840)
                    {
                        if (stall.ElapsedMilliseconds > 1500)
                            throw new IOException("Audio device is not consuming samples");
                        Thread.Sleep(4);
                        continue;
                    }
                    long from = (first + sent) % duration;
                    int frames = (int)Math.Min(960, duration - from);
                    var block = samples.AsSpan(0, frames * 2);
                    player.Audio(low + from, block);
                    if (stopped)
                        return;
                    output.Push(block);
                    sent += frames;
                }
            }
            catch (Exception ex) { Dispatcher.UIThread.Post(() => { if (!stopped) error(ex.Message); }); }
        })
        {
            IsBackground = true,
            Name = "Oak Effects audio"
        };
        thread.Start();
    }
}
