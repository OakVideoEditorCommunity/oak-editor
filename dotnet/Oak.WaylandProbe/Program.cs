using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.Wayland;
using System.Runtime.InteropServices;

internal sealed partial class Plane : IWaylandSubsurfaceRenderer
{
    [LibraryImport("oakplane")] private static partial nint plane_open(nint display, nint surface, int pq);
    [LibraryImport("oakplane")] private static unsafe partial int plane_draw(nint plane, byte* pixels);
    [LibraryImport("oakplane")] private static partial int plane_close(nint plane);
    internal sealed class Stats
    {
        internal int Opened, Closed, Frames, Presented, Width, InitialWidth, Before;
        internal bool Valid(string name)
        {
            Console.WriteLine($"{name} opened={Opened} closed={Closed} frames={Frames} presented={Presented}");
            return Opened == 2 && Closed == Opened && Frames >= 4 && Presented >= 2;
        }
    }
    internal static readonly Stats P3 = new(), PQ = new();
    private readonly Stats stats;
    private readonly byte[] pixels;
    private readonly nint handle;

    public Plane(nint display, nint surface, bool pq, byte[] pixels)
    {
        stats = pq ? PQ : P3;
        this.pixels = pixels;
        handle = plane_open(display, surface, pq ? 1 : 0);
        if (handle == 0) throw new InvalidOperationException("Missing XR30 or color protocol");
        Interlocked.Increment(ref stats.Opened);
    }

    public PixelSize GetBufferSize(PixelSize suggestedSize) => new(1024, 32);
    public bool CommitsSurface => false;
    public unsafe void Draw(PixelSize size)
    {
        fixed (byte* ptr = pixels)
            if (plane_draw(handle, ptr) < 0) throw new InvalidOperationException("Frame submission failed");
        Volatile.Write(ref stats.Width, size.Width);
        Console.WriteLine($"draw {size.Width}x{size.Height}");
        Interlocked.Increment(ref stats.Frames);
    }

    public void Dispose()
    {
        Interlocked.Add(ref stats.Presented, plane_close(handle));
        Interlocked.Increment(ref stats.Closed);
    }
}

internal sealed class Probe : Application
{
    private static byte[] Load(string name)
    {
        var pixels = File.ReadAllBytes(name);
        if (pixels.Length != 1024 * 32 * 4) throw new InvalidDataException(name);
        return pixels;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException();
        bool failed = false;
        WaylandSubsurfaceControl Create(string name, bool pq)
        {
            var pixels = Load(name);
            var plane = new WaylandSubsurfaceControl((d, s) => new Plane(d, s, pq, pixels)) { Height = 32 };
            plane.Failed += e => { failed = true; Console.Error.WriteLine(e); };
            return plane;
        }
        var left = Create("p3.xr30", false);
        var right = Create("decoded.xr30", true);
        var clip = new Border { ClipToBounds = true, Child = right, Height = 32 };
        var panel = new StackPanel
        {
            Margin = new Thickness(12), Spacing = 10,
            Children = { new TextBlock { Text = "Oak   /   Display P3" }, left,
                new TextBlock { Text = "Sequence   /   BT.2020 PQ" }, clip }
        };
        var window = new Window { Title = "Oak · Wayland subsurfaces", Width = 560, Height = 210, Content = panel };
        desktop.MainWindow = window;
        window.Opened += (_, _) =>
        {
            int step = 0;
            Plane.Stats[] viewers = [Plane.P3, Plane.PQ];
            DispatcherTimer.Run(() =>
            {
                switch (++step)
                {
                    case 1:
                        foreach (var v in viewers) v.InitialWidth = Volatile.Read(ref v.Width);
                        window.Width = 680;
                        break;
                    case 2:
                        if (viewers.Any(v => v.InitialWidth <= 0 || Volatile.Read(ref v.Width) <= v.InitialWidth))
                        {
                            failed = true;
                            Console.Error.WriteLine("Missing resize");
                        }
                        clip.IsVisible = false;
                        break;
                    case 3: clip.IsVisible = true; break;
                    case 4: panel.Children.Remove(left); break;
                    case 5: panel.Children.Insert(1, left); break;
                    case 6:
                        foreach (var v in viewers) v.Before = Volatile.Read(ref v.Frames);
                        left.RequestFrame();
                        right.RequestFrame();
                        break;
                    case 7:
                        if (viewers.Any(v => Volatile.Read(ref v.Frames) <= v.Before)) { failed = true; Console.Error.WriteLine("Idle redraw failed"); }
                        clip.Height = 16;
                        break;
                    case 8: clip.Height = 32; break;
                    case 9: panel.Children.Clear(); break;
                    case 10:
                        bool ok = Plane.P3.Valid("P3") & Plane.PQ.Valid("PQ") & !failed;
                        if (ok) Console.WriteLine("SUBSURFACES_OK");
                        desktop.Shutdown(ok ? 0 : 1);
                        return false;
                }
                return true;
            }, TimeSpan.FromMilliseconds(220));
        };
        base.OnFrameworkInitializationCompleted();
    }

    public static int Main(string[] args)
    {
        var wayland = new WaylandPlatformOptions();
        try
        {
            if (args is ["shutdown"])
            {
                AppBuilder.Configure<Application>().With(wayland).UseWayland().UseSkia().UseHarfBuzz()
                    .SetupWithoutStarting();
                Console.WriteLine("READY");
                if (Console.ReadLine() != "stop") return 2;
                Console.WriteLine("STOPPING");
                if (!wayland.ShutdownWorker()) return 3;
                Console.WriteLine("JOINED");
                return 0;
            }
            if (args is ["play" or "stream", var fps, var seconds])
                return Playback.Run(int.Parse(fps), int.Parse(seconds), args[0] == "stream", wayland);
            return AppBuilder.Configure<Probe>().With(wayland).UseWayland().UseSkia().UseHarfBuzz()
                .StartWithClassicDesktopLifetime(args);
        }
        finally { wayland.ShutdownWorker(); }
    }
}
