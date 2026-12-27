using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

/// <summary>Single non-interactive overlay. Only the visible slice contributes drawing commands.</summary>
internal sealed class WaveLayer(ScrollViewer scroll) : Control
{
    internal record struct WaveClip(double X, double Width, double Y, AudioSource Source);
    private readonly List<WaveClip> clips = [];
    private readonly Pen pen = new(Brush.Parse("#BAF6E0"));
    private readonly CancellationTokenSource closing = new();
    private readonly WaveCache cache = new();
    private Dictionary<string, Waveform> shown = [];
    private double scale;
    private int revision;
    private bool running;
    internal int Columns { get; private set; }
    internal int Extractions => cache.Extractions;

    /// <summary>Drop waveform entries from the previous timeline.</summary>
    internal void Reset(double pixelsPerSecond)
    {
        scale = pixelsPerSecond;
        clips.Clear();
        shown.Clear();
        Columns = 0;
    }

    /// <summary>Register audio for waveform display.</summary>
    internal void Add(WaveClip clip) => clips.Add(clip);
    private Task worker = Task.CompletedTask;
    /// <summary>Cancel pending peak requests.</summary>
    internal void Stop()
    {
        closing.Cancel();
        worker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
    }

    /// <summary>Check peak coverage against the visible timeline.</summary>
    private bool Visible(WaveClip clip) => clip.X < scroll.Offset.X + scroll.Viewport.Width &&
        clip.X + clip.Width > scroll.Offset.X && clip.Y + 50 > scroll.Offset.Y &&
        clip.Y < scroll.Offset.Y + scroll.Viewport.Height;

    /// <summary>Schedule missing waveform data.</summary>
    internal void Refresh()
    {
        revision++;
        InvalidateVisual();
        if (!running && !closing.IsCancellationRequested) _ = RefreshAsync();
    }

    /// <summary>Load peaks without publishing results for stale entries.</summary>
    private async Task RefreshAsync()
    {
        running = true;
        try
        {
            var token = closing.Token;
            while (!token.IsCancellationRequested)
            {
                int version = revision;
                var paths = clips.Where(Visible).Select(c => c.Source.Path).Distinct().ToArray();
                var next = new Dictionary<string, Waveform>();
                int budget = WaveCache.Limit;
                foreach (string path in paths)
                {
                    if (budget == 0 || next.Count == 128) break;
                    var read = Task.Run(() => cache.Read(path, token, budget), token);
                    worker = read;
                    var wave = await read;
                    if (version != revision) break;
                    if (wave == null) continue;
                    budget -= wave.Count;
                    next.Add(path, wave);
                }
                if (version != revision) continue;
                shown = next;
                InvalidateVisual();
                break;
            }
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
        finally { running = false; }
    }

    /// <summary>Draw waveforms clipped to their lanes.</summary>
    public override void Render(DrawingContext context)
    {
        Columns = 0;
        foreach (var clip in clips)
        {
            if (!Visible(clip) || !shown.TryGetValue(clip.Source.Path, out var wave)) continue;
            double left = Math.Max(0, Math.Floor(scroll.Offset.X - clip.X));
            double right = Math.Min(clip.Width - 1, scroll.Offset.X + scroll.Viewport.Width - clip.X);
            for (double x = left; x < right; x++)
            {
                var peak = wave.Range(clip.Source.Time(x / scale), clip.Source.Time(Math.Min(x + 1, right) / scale));
                double at = clip.X + x + .5, mid = clip.Y + 38;
                context.DrawLine(pen, new(at, mid - Math.Clamp(peak.High, 0, 1) * 12 - .5),
                    new(at, mid - Math.Clamp(peak.Low, -1, 0) * 12 + .5));
                if (peak.High > 0 || peak.Low < 0) Columns++;
            }
        }
    }
}

/// <summary>Accessed serially by the overlay worker. At most 64 MiB of cached peak pairs.</summary>
internal sealed class WaveCache
{
    internal const int Limit = 8_000_000;
    private readonly record struct Key(string Path, long Length, DateTime Modified);
    private readonly Dictionary<Key, Waveform?> data = [];
    private readonly Queue<Key> order = new();
    private int count;
    private readonly Dictionary<Key, int> deferred = [];
    internal int Extractions { get; private set; }

    /// <summary>Read peak data for the requested interval.</summary>
    internal Waveform? Read(string path, CancellationToken token, int budget = Limit)
    {
        try
        {
            var file = new FileInfo(path);
            // Identify the source version used by the cache.
            Key Stamp() => new(path, file.Length, file.LastWriteTimeUtc);
            var key = Stamp();
            if (data.TryGetValue(key, out var hit)) return hit?.Count > budget ? null : hit;
            if (deferred.TryGetValue(key, out int required) && required > budget) return null;
            Extractions++;
            Waveform? wave;
            try { wave = Waveform.Extract(path, cancel: token); }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                // Avoid decoding a corrupt or oversized source on each scroll.
                wave = null;
            }
            int size = wave?.Count ?? 0;
            file.Refresh();
            if (key != Stamp()) return null;
            if (size > budget)
            {
                if (deferred.Count >= 128) deferred.Clear();
                deferred[key] = size;
                return null;
            }
            deferred.Remove(key);
            while (count + size > Limit || order.Count >= 128)
                if (data.Remove(order.Dequeue(), out var old)) count -= old?.Count ?? 0;
            data.Add(key, wave);
            count += size;
            order.Enqueue(key);
            return wave;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
