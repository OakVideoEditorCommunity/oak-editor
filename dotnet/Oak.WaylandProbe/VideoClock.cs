using System.Diagnostics;
using Avalonia.Wayland;

internal sealed partial class Playback
{
    private volatile bool stopping;
    private volatile Exception? pumpError;
    private Thread? pump;

    /// <summary>Advance playback from elapsed time independently of compositor callback cadence.</summary>
    private void StartClock(Stopwatch clock, WaylandSubsurfaceControl surface)
    {
        pump = new Thread(() =>
        {
            try
            {
                // Only this thread advances the playback timestamp. At most one
                // request is outstanding, including while KWin is disconnected.
                long previous = Stopwatch.GetTimestamp();
                while (!stopping)
                {
                    double gap = Stopwatch.GetElapsedTime(previous).TotalMilliseconds;
                    previous = Stopwatch.GetTimestamp();
                    if (gap > 100) Console.Error.WriteLine($"{DateTime.UtcNow:O} clock gap_ms={gap:F1}");
                    int next = (int)(clock.Elapsed.TotalSeconds * fps);
                    if (next >= seconds * fps) return;
                    int current = Volatile.Read(ref tick);
                    if (next > current && Volatile.Read(ref completed) >= current && clip.Prepare(next))
                    {
                        Volatile.Write(ref tick, next);
                        surface.RequestVideoFrame();
                    }
                    Thread.Sleep(1);
                }
            }
            catch (Exception error) { pumpError = error; }
        }) { IsBackground = true, Name = "Oak video clock" };
        pump.Start();
    }
}
