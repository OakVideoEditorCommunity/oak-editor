using System.Collections.Concurrent;
using System.Diagnostics;
using Quercus;

/// <summary>Decode ahead without blocking the UI or the Wayland worker.</summary>
internal sealed class FrameStream : IDisposable
{
    private readonly BlockingCollection<(int Tick, VideoFrame Frame)> ready = new(4);
    private readonly CancellationTokenSource stop = new();
    private readonly Task producer;
    private readonly List<double> times = new();
    private VideoFrame? current;
    private int lastTick = -1;
    private int consumed, dropped, requested, late, maxLag;
    private VideoFrame? pending;

    /// <summary>Start decoding and acquire the initial frame before exposing the stream.</summary>
    public FrameStream(int fps)
    {
        producer = Task.Run(() => Produce(fps, stop.Token));
        try { current = ready.Take().Frame; }
        catch (InvalidOperationException)
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Feed the ready queue from the decoder until cancellation.</summary>
    private void Produce(int fps, CancellationToken token)
    {
        try
        {
            using var decoder = new VideoDecoder($"artifacts/play-{fps}.mkv");
            for (int tick = 0; !token.IsCancellationRequested; tick++)
            {
                tick = Math.Max(tick, Volatile.Read(ref requested));
                int i = tick % 12;
                long start = Stopwatch.GetTimestamp();
                var frame = decoder.DecodeRgbaFloat(new Rational(i, fps));
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                times.Add(ms);
                if (ms > 100) Console.Error.WriteLine($"{DateTime.UtcNow:O} slow decode tick={tick} ms={ms:F1}");
                try
                {
                    frame.ReadPixels((data, _) =>
                    {
                        if (frame.Width != (fps == 30 ? 1920 : 3840) ||
                            frame.Height != (fps == 30 ? 1080 : 2160) ||
                            Math.Round(data[0] * 1023) != 80 + 24 * i)
                            throw new InvalidDataException($"Unexpected streaming frame {i}");
                    });
                    ready.Add((tick, frame), token);
                }
                catch { frame.Dispose(); throw; }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { ready.CompleteAdding(); }
    }

    // UI thread. Prefer the requested timestamp. After a stall, show the
    // newest available frame even when the decoder is slower than real time.
    /// <summary>Publish the requested tick and check for a decoded replacement without blocking
    /// presentation.</summary>
    public bool Prepare(int tick)
    {
        Volatile.Write(ref requested, tick);
        if (!ready.TryTake(out var item)) return producer.IsCompleted;
        while (item.Tick < tick && ready.TryTake(out var newer))
        {
            item.Frame.Dispose();
            dropped++;
            item = newer;
        }
        if (item.Tick < tick) late++;
        maxLag = Math.Max(maxLag, tick - item.Tick);
        Volatile.Write(ref pending, item.Frame);
        return true;
    }

    // Worker only. A geometry update can request the same frame again.
    /// <summary>Advance frame ownership only once per tick even when the surface redraws.</summary>
    public VideoFrame Next(int tick)
    {
        if (tick != lastTick && lastTick >= 0)
        {
            var next = Interlocked.Exchange(ref pending, null)
                ?? throw new InvalidOperationException("Decoder stopped");
            current!.Dispose();
            current = next;
        }
        if (tick != lastTick) consumed++;
        lastTick = tick;
        return current!;
    }

    /// <summary>Stop production before disposing queued and currently displayed frames.</summary>
    public void Dispose()
    {
        stop.Cancel();
        try { producer.GetAwaiter().GetResult(); }
        finally
        {
            current?.Dispose();
            if (pending != null) { pending.Dispose(); dropped++; }
            while (ready.TryTake(out var item)) item.Frame.Dispose();
            ready.Dispose();
            stop.Dispose();
        }
        times.Sort();
        Console.WriteLine($"decoded={times.Count} consumed={consumed} dropped={dropped} late={late} max_lag={maxLag} decode_p50={times[times.Count/2]:F3}ms decode_p95={times[times.Count*95/100]:F3}ms");
    }
}
