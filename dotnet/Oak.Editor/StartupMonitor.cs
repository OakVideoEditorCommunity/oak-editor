using System.Diagnostics;
using Oak.Application;

/// <summary>A short-lived child survives even a native crash during discovery.
/// No on-disk sentinel, inherited project credentials, or stale PID checks.</summary>
internal static class StartupMonitor
{
    private static Process? monitor;

    /// <summary>Start monitoring the vulnerable startup interval.</summary>
    internal static void Arm(bool worker)
    {
        try
        {
            var start = Workspace.EditorProcess();
            start.ArgumentList.Add("--startup-monitor");
            start.ArgumentList.Add(worker ? "worker" : "inline");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.RedirectStandardInput = true;
            monitor = Process.Start(start);
            monitor?.StandardInput.WriteLine("starting");
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine($"Startup monitor unavailable ({e.GetType().Name})");
        }
    }

    /// <summary>Signal successful startup and detach the monitor once.</summary>
    internal static void Ready()
    {
        using var child = Interlocked.Exchange(ref monitor, null);
        if (child == null) return;
        try
        {
            child.StandardInput.WriteLine("ready");
            child.StandardInput.Close();
        }
        catch (IOException) { Console.Error.WriteLine("Startup monitor disconnected"); }
    }

    /// <summary>Relaunch with the requested recovery mode.</summary>
    internal static void Restart(bool safe)
    {
        // Return to the manager. Do not repeat a failing file/extension open
        // or replay a database handoff that belonged to the original process.
        var start = Workspace.EditorProcess();
        start.ArgumentList.Add(safe ? "--safe-mode" : "--ofx-worker");
        using var process = Process.Start(start) ?? throw new IOException("Oak");
    }
}
