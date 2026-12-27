using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Oak.Application;
using Quercus;

/// <summary>Own the desktop process log for its full lifetime, including native teardown.</summary>
internal static partial class DesktopLog
{
    private static Timer? maintenance;
    private static readonly List<AnonymousPipeServerStream> pipes = [];

    /// <summary>Route managed and native diagnostics to persistent editor logs.</summary>
    internal static void Start(bool diagnostics, bool recovery)
    {
        var log = new EditorLog(OakPaths.Current.Logs, diagnostics ? "Debug" : Environment.GetEnvironmentVariable("OAK_LOG_LEVEL"));
        log.Maintain();
        maintenance = new Timer(_ => log.Maintain(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        Console.SetOut(new Destination(log, 1));
        Console.SetError(new Destination(log, 3));
        Capture(log, 1);
        Capture(log, 2);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write(4, e.ExceptionObject.ToString() ?? "Unhandled exception");
        log.Write(1, "Oak starting");
        if (diagnostics)
            log.Write(0, $"Troubleshooting pid={Environment.ProcessId} os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} Oak={typeof(App).Assembly.GetName().Version}");
        if (!recovery) EngineLog.Configure(log.Minimum, log.Write);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            maintenance.Dispose();
            log.Write(1, "Oak exiting");
            log.Dispose();
        };
    }

    private sealed class Destination(EditorLog log, int level) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        /// <summary>Complete a log record at a line boundary.</summary>
        public override void WriteLine(string? value) => log.Write(level, value ?? "");
        /// <summary>Forward nonempty text fragments at the writer’s configured severity.</summary>
        public override void Write(string? value) { if (!string.IsNullOrEmpty(value)) log.Write(level, value); }
        /// <summary>Preserve single-character writes from TextWriter callers.</summary>
        public override void Write(char value) => log.Write(level, value.ToString());
    }

    // FFmpeg and third-party plugins may bypass both Console and the Quercus
    // log callback. Drain their descriptors independently of the UI thread.
    /// <summary>Redirect process output so native libraries share the application’s log
    /// destination.</summary>
    private static void Capture(EditorLog log, int fd)
    {
        try
        {
            var pipe = new AnonymousPipeServerStream(PipeDirection.In);
            var handle = pipe.ClientSafePipeHandle.DangerousGetHandle();
            bool redirected = OperatingSystem.IsWindows()
                ? SetStdHandle(fd == 1 ? -11 : -12, handle) != 0
                : Dup2((int)handle, fd) >= 0;
            if (!redirected) { pipe.Dispose(); return; }
            pipes.Add(pipe);
            new Thread(() =>
            {
                try
                {
                    using var reader = new StreamReader(pipe);
                    while (reader.ReadLine() is { } line) log.Write(fd == 1 ? 1 : 2, line);
                }
                catch (IOException) { }
            }) { IsBackground = true, Name = $"Oak log {fd}" }.Start();
        }
        catch (IOException e) { log.Write(2, e.Message); }
    }

    /// <summary>Duplicate a descriptor onto a standard stream.</summary>
    [LibraryImport("libc", EntryPoint = "dup2")]
    private static partial int Dup2(int source, int target);
    /// <summary>Replace the Windows standard handle used by native writers.</summary>
    [LibraryImport("kernel32.dll")]
    private static partial int SetStdHandle(int kind, nint handle);
}
