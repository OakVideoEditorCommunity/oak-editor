using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Oak.Application;

internal sealed partial class Viewer
{
    /// <summary>Exercise the desktop surface through a real application lifetime.</summary>
    internal async Task CheckSurface()
    {
        int[] codes = [0, 127, 255, 30, 0, 192, 1, 254, 255];
        var pixels = new float[W * H * 4];
        foreach (int code in codes)
        {
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = code / 255f;
                pixels[i + 1] = 0;
                pixels[i + 2] = 1 - pixels[i];
                pixels[i + 3] = 1;
            }
            ShowGrid(new(W, H, false, pixels));
            for (int i = 0; i < 100 && !Presented; i++) await Task.Delay(25);
            if (!Presented || plane.Sample() != (code << 16 | (255 - code)))
                throw new Exception($"Incorrect surface at {code}");
        }
        // The final red patch stays paused throughout both policy changes.
        if (Environment.GetEnvironmentVariable("OAK_TEST_ADOBE_ICC") is { } path)
        {
            App.Defaults = App.Defaults with { UseDisplayProfile = true, DisplayProfilePath = path };
            for (int i = 0; i < 120 && plane.Sample() == 0xff0000; i++) await Task.Delay(25);
            if (plane.Sample() >> 16 is < 210 or > 225) throw new Exception("Paused viewer missed ICC transform");
            App.Defaults = App.Defaults with { UseDisplayProfile = false };
            for (int i = 0; i < 120 && plane.Sample() != 0xff0000; i++) await Task.Delay(25);
            if (plane.Sample() != 0xff0000) throw new Exception("Paused viewer retained stale ICC transform");
            Console.WriteLine("PAUSED_PROFILE_OK");
        }
        Console.WriteLine("DESKTOP_SURFACE_OK");
        Console.WriteLine("OAK_EDITOR_OK");
    }
}

internal sealed class SurfaceSmoke : Application
{
    /// <summary>Set up the test window after Avalonia initializes its desktop services.</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) throw new InvalidOperationException();
        App.Defaults = App.Defaults with { UseDisplayProfile = false };
        var transport = new PreviewTransport();
        var viewer = new Viewer(transport, "Preview", Console.Error.WriteLine);
        var window = new Window { Width = 800, Height = 500, Content = viewer, Title = "Oak SDR test" };
        desktop.MainWindow = window;
        window.Opened += (_, _) => DispatcherTimer.RunOnce(async () =>
        {
            try { await viewer.CheckSurface(); }
            catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); return; }
            finally { transport.Dispose(); }
            desktop.Shutdown();
        }, TimeSpan.FromMilliseconds(300));
        base.OnFrameworkInitializationCompleted();
    }
}
