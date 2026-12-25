using System.Globalization;
using System.Text;

namespace Oak.Application;

/// <summary>One UTF-8 file per process and UTC day so independent editors never contend for a writer.</summary>
public sealed class EditorLog : IDisposable
{
    private static readonly string[] Levels = ["Debug", "Info", "Warning", "Error", "Fatal"];
    private readonly string directory;
    private readonly Func<DateTime> clock;
    private readonly object gate = new();
    private StreamWriter? writer;
    private DateTime day;
    private bool closed;
    public int Minimum { get; }

    public EditorLog(string directory, string? level = null, Func<DateTime>? utcNow = null)
    {
        this.directory = directory;
        clock = utcNow ?? (() => DateTime.UtcNow);
        int index = Array.FindIndex(Levels, s => s.Equals(level?.Trim(), StringComparison.OrdinalIgnoreCase));
        Minimum = index < 0 ? 1 : index;
    }

    public void Write(int level, string message)
    {
        if (level < Minimum || level >= Levels.Length) return;
        lock (gate)
        {
            if (closed) return;
            var now = clock();
            try
            {
                Rotate(now.Date);
                writer?.WriteLine(FormattableString.Invariant($"{now:O} [{Levels[level]}] {message}"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CloseFile(); }
        }
    }

    // Called even when filtering suppresses all output or the application is idle.
    public void Maintain()
    {
        lock (gate)
        {
            if (closed) return;
            try { Rotate(clock().Date); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CloseFile(); }
        }
    }

    private void Rotate(DateTime today)
    {
        if (today == day && writer != null) return;
        CloseFile();
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string name = FormattableString.Invariant($"oak-{today:yyyyMMdd}-{Environment.ProcessId}.log");
        var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        writer = new StreamWriter(Path.Combine(directory, name), new UTF8Encoding(false), options) { AutoFlush = true };
        day = today;
        foreach (string path in Directory.EnumerateFiles(directory, "oak-????????-*.log"))
        {
            string file = Path.GetFileName(path);
            if (file.Length < 18 || !file.StartsWith("oak-", StringComparison.Ordinal) || file[12] != '-' ||
                !file.EndsWith(".log", StringComparison.Ordinal) ||
                !int.TryParse(file.AsSpan(13, file.Length - 17), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0 ||
                !DateTime.TryParseExact(file.AsSpan(4, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                (today - date).Days <= 14) continue;
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private void CloseFile()
    {
        try { writer?.Dispose(); }
        catch (IOException) { }
        writer = null;
    }

    public void Dispose()
    {
        lock (gate) { closed = true; CloseFile(); }
    }
}
