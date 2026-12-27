using System.Diagnostics;
using System.Runtime.InteropServices;
using Quercus;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.Wayland;

internal sealed class Loop : IDisposable
{
    private readonly VideoFrame[] frames = new VideoFrame[12];
    private readonly FrameStream? stream;
    /// <summary>Check streaming readiness or immediately accept a predecoded loop.</summary>
    public bool Prepare(int tick) => stream?.Prepare(tick) ?? true;
    /// <summary>Return a frame together with its upload slot for this presentation tick.</summary>
    public (VideoFrame Frame, int Slot) Next(int tick) => stream is null
        ? (frames[tick % frames.Length], tick % frames.Length)
        : (stream.Next(tick), -1 - tick % 3);
    public readonly int Width, Height;

    /// <summary>Select the test raster and choose live decode or reusable frame storage.</summary>
    public Loop(int fps, bool streaming)
    {
        Width = fps == 30 ? 1920 : 3840;
        Height = fps == 30 ? 1080 : 2160;
        if (streaming)
        {
            stream = new FrameStream(fps);
            return;
        }
        using var decoder = new VideoDecoder($"artifacts/play-{fps}.mkv");
        try
        {
            for (int i = 0; i < frames.Length; i++)
            {
                var frame = frames[i] = decoder.DecodeRgbaFloat(new Rational(i, fps));
                frame.ReadPixels((data, _) =>
                {
                    if (frame.Width != Width || frame.Height != Height ||
                        Math.Round(data[0] * 1023) != 80 + i * 24)
                        throw new InvalidDataException($"Invalid frame {i}");
                });
            }
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Release the active streaming or predecoded playback resources.</summary>
    public void Dispose()
    {
        stream?.Dispose();
        foreach (var frame in frames) frame?.Dispose();
    }
}

internal sealed partial class Playback : Application
{
    private sealed partial class Gpu : IWaylandSubsurfaceRenderer
    {
        /// <summary>Attach the GPU presenter to the Wayland surface.</summary>
        [LibraryImport("oakgpu")] private static partial nint gpu_open(nint display, nint surface);
        /// <summary>Drain the presenter and return its remaining presentation count.</summary>
        [LibraryImport("oakgpu")] private static partial int gpu_close(nint handle);
        /// <summary>Submit a selected GPU slot to the native presenter.</summary>
        [LibraryImport("oakgpu")] private static partial int gpu_draw(nint handle, int index, nint data, int stride, int w, int h);
        private readonly nint handle;
        private readonly Playback owner;
        /// <summary>Initialize native presentation using the owning probe’s playback
        /// configuration.</summary>
        public Gpu(Playback owner, nint display, nint surface)
        {
            this.owner = owner;
            // Reserve the clip before entering WSI. A reconnect can be opening
            // a new renderer while the old one is already fully detached.
            lock (owner.lifetime)
            {
                if (owner.stopping) throw new OperationCanceledException();
                owner.active++;
            }
            try
            {
                handle = gpu_open(display, surface);
                if (handle == 0) throw new InvalidOperationException("Vulkan setup failed");
                Console.WriteLine($"attach {Interlocked.Increment(ref owner.opens)}");
            }
            catch
            {
                lock (owner.lifetime) owner.active--;
                throw;
            }
        }
        /// <summary>Keep the buffer at source resolution independently of window layout.</summary>
        public PixelSize GetBufferSize(PixelSize suggestedSize) => new(clip.Width, clip.Height);
        public bool CommitsSurface => true;
        /// <summary>Read the current clock tick and submit its matching frame.</summary>
        public unsafe void Draw(PixelSize size)
        {
            int tick = Volatile.Read(ref owner.tick);
            var (f, index) = clip.Next(tick);
            long start = Stopwatch.GetTimestamp();
            int result = -1;
            f.ReadPixels((data, stride) =>
            {
                fixed (float* p = data)
                    result = gpu_draw(handle, index, (nint)p, stride * sizeof(float), clip.Width, clip.Height);
            });
            if (result == 1) return; // Replayed on the next connection.
            if (result != 0) throw new InvalidOperationException($"Vulkan frame error {result}");
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (ms > 100) Console.Error.WriteLine($"{DateTime.UtcNow:O} slow GPU submission tick={tick} ms={ms:F1}");
            if (tick > fps * 2) owner.timings.Add(ms);
            Interlocked.Increment(ref owner.drawn);
            Volatile.Write(ref owner.completed, tick);
        }
        /// <summary>Include pending presentations in the final count before tearing down
        /// playback.</summary>
        public void Dispose()
        {
            try
            {
                Interlocked.Add(ref owner.presented, gpu_close(handle));
                Console.WriteLine($"detach {Interlocked.Increment(ref owner.closes)}");
            }
            finally { lock (owner.lifetime) owner.active--; }
        }
    }

    private static Loop clip = null!;
    private static int fps, seconds;
    private static bool finished;
    private readonly List<double> timings = new();
    private readonly object lifetime = new();
    private int active;
    private int opens, closes, presented, drawn, tick, completed = -1;

    /// <summary>Start the timed Wayland playback experiment for the selected source mode.</summary>
    internal static int Run(int rate, int duration, bool streaming, WaylandPlatformOptions wayland)
    {
        if (rate is not (30 or 60) || duration is < 3 or > 7200) return 2;
        fps = rate;
        seconds = duration;
        clip = new Loop(fps, streaming);
        int status = AppBuilder.Configure<Playback>().With(wayland).UseWayland().UseSkia().UseHarfBuzz()
            .StartWithClassicDesktopLifetime([]);
        return finished ? status : 1;
    }

    /// <summary>Create the test window and playback surface on the application thread.</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException();
        var surface = new WaylandSubsurfaceControl((d, s) => new Gpu(this, d, s));
        var window = new Window { Title = "Oak GPU playback", Width = 720, Height = 405, Content = surface };
        desktop.MainWindow = window;
        bool failed = false, cancelled = false;
        window.Closing += (_, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            cancelled = true; // Early close must drain, and cannot certify a run.
            Console.WriteLine("close requested");
        };
        surface.Failed += e =>
        {
            if (stopping && e is OperationCanceledException) return;
            failed = true;
            Console.Error.WriteLine(e);
        };
        window.ScalingChanged += (_, _) => Console.WriteLine($"scale={window.RenderScaling} frames={drawn}");
        window.Opened += (_, _) =>
        {
            var clock = Stopwatch.StartNew();
            int lastReport = 0;
            bool injected = false;
            bool draining = false, started = false;
            long previous = Stopwatch.GetTimestamp();
            DispatcherTimer.Run(() =>
            {
                double gap = Stopwatch.GetElapsedTime(previous).TotalMilliseconds;
                previous = Stopwatch.GetTimestamp();
                if (!started && !failed && !cancelled)
                {
                    if (Volatile.Read(ref completed) < 0 && clock.Elapsed.TotalSeconds < 8) return true;
                    failed = Volatile.Read(ref completed) < 0;
                    Console.WriteLine($"startup_ms={clock.Elapsed.TotalMilliseconds:F1}");
                    clock.Restart();
                    if (!failed) StartClock(clock, surface);
                    started = true;
                }
                if (gap > 100) Console.Error.WriteLine($"{DateTime.UtcNow:O} UI timer gap_ms={gap:F1}");
                int next = (int)(clock.Elapsed.TotalSeconds * fps);
                if (next >= (lastReport + 1) * fps)
                {
                    lastReport = next / fps;
                    if (lastReport <= 10 || lastReport % 15 == 0)
                        Console.WriteLine($"t={lastReport} draws={drawn} tick={completed} scale={window.RenderScaling}");
                }
                if (!injected && lastReport >= 3 && Environment.GetEnvironmentVariable("OAK_PROBE_STALL") == "1")
                {
                    injected = true;
                    int before = Volatile.Read(ref drawn);
                    Thread.Sleep(1200);
                    Console.WriteLine($"busy_draws={Volatile.Read(ref drawn) - before}");
                }
                if (!failed && pumpError is { } error)
                {
                    Console.Error.WriteLine(error);
                    failed = true;
                }
                if (!draining && (cancelled || failed || next >= seconds * fps))
                {
                    lock (lifetime) stopping = true;
                    draining = true;
                    window.Content = null;
                    return true;
                }
                if (draining)
                {
                    if (pump?.IsAlive == true) return true;
                    lock (lifetime) if (active != 0) return true;
                    timings.Sort();
                    double p95 = timings.Count > 0 ? timings[timings.Count * 95 / 100] : -1;
                    Console.WriteLine($"end frames={drawn} presented={presented} elapsed={clock.Elapsed.TotalSeconds:F3} p95={p95:F3}ms opens={opens} closes={closes}");
                    bool clean = !failed && pumpError == null && opens == closes;
                    bool ok = clean && !cancelled && opens > 0 && presented > seconds * fps * .8;
                    clip.Dispose();
                    finished = true;
                    desktop.Shutdown(ok ? 0 : clean && cancelled ? 2 : 1);
                    return false;
                }
                return true;
            }, TimeSpan.FromMilliseconds(10));
        };
        base.OnFrameworkInitializationCompleted();
    }
}
