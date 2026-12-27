using System.Diagnostics;
using System.Text;
using Avalonia.Threading;

internal sealed partial class Workspace
{
    internal string? ExtensionManifest { get; init; }
    private Process? reader;
    private readonly CancellationTokenSource stopReader = new();

    // Explicitly requested trusted plugins only. The child host parses plugin.toml,
    // negotiates OPP/1 grants and owns heartbeat, restart and shutdown.
    /// <summary>Start the external command and its protocol loop.</summary>
    private void StartExtension(string manifest)
    {
        if (stopReader.IsCancellationRequested || reader != null) throw new InvalidOperationException("Extension already started");
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "oak-opp-reader.exe" : "oak-opp-reader");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false, true),
            StandardOutputEncoding = new UTF8Encoding(false, true),
            ArgumentList = { Path.GetFullPath(manifest) }
        };
        if (AllowEdits) start.ArgumentList.Add("--allow-timeline");
        start.Environment.Clear();
        foreach (var key in new[] { "HOME", "PATH" })
            if (Environment.GetEnvironmentVariable(key) is string value) start.Environment[key] = value;
        reader = Process.Start(start) ?? throw new IOException("Cannot start extension host");
        _ = ServeExtension(reader, stopReader.Token);
    }

    /// <summary>Exchange messages with the running extension.</summary>
    private async Task ServeExtension(Process process, CancellationToken token)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync(token) is string request)
            {
                token.ThrowIfCancellationRequested();
                // Yield to playback/input even when the pipe already contains another call.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, token);
                token.ThrowIfCancellationRequested();
                string answer = AllowEdits ? await DispatchExtension(request) : document.AnswerExtension(request);
                await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(answer + "\n"), token);
            }
            if (!windowClosed) status.Text = Labels.ExtensionStopped;
        }
        catch (Exception ex)
        {
            if (!windowClosed) status.Text = $"{Labels.ExtensionStopped} {ex.Message}";
        }
        finally { StopExtension(); }
    }

    /// <summary>Stop serving requests and release the child process.</summary>
    private void StopExtension()
    {
        if (reader is not { } process) return;
        reader = null;
        try
        {
            stopReader.Cancel();
            if (extensionToken != null) EndExtensionEdit(false);
        }
        finally { Reap(process); }
    }

    /// <summary>Finish child cleanup outside the interaction path.</summary>
    private static void Reap(Process process)
    {
        using (process)
        {
            try { process.StandardInput.BaseStream.Dispose(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                Console.Error.WriteLine(ex.Message);
            }
            finally
            {
                if (!process.WaitForExit(6500))
                {
                    process.Kill(entireProcessTree: true);
                    if (!process.WaitForExit(2000)) throw new TimeoutException("Extension host did not exit");
                }
            }
        }
    }
}
