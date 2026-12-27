using Oak.Application;
using Xunit;

namespace Oak.UnitTests;

public sealed class EditorLogTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private DateTime now = new(2026, 1, 1, 23, 59, 59, DateTimeKind.Utc);

    /// <summary>Close the test logger and clean its directory.</summary>
    public void Dispose() => directory.Delete(recursive: true);
    /// <summary>Locate the dated log file.</summary>
    private string FilePath(string name) => Path.Combine(directory.FullName, name);

    // Windows readers must explicitly share the live writer while verifying flushes.
    /// <summary>Inspect the current log while logging remains active.</summary>
    private static string ReadActive(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }

    /// <summary>Respect the configured severity floor.</summary>
    [Theory]
    [InlineData(null, 1)]
    [InlineData("unknown", 1)]
    [InlineData("dEbUg", 0)]
    [InlineData("INFO", 1)]
    [InlineData("warning", 2)]
    [InlineData("Error", 3)]
    [InlineData("Fatal", 4)]
    public void WritesOnlyMessagesAtOrAboveThreshold(string? level, int threshold)
    {
        using var log = new EditorLog(directory.FullName, level, () => now);
        for (int i = 0; i <= 4; i++) log.Write(i, $"message-{i}");

        var text = ReadActive(FilePath($"oak-20260101-{Environment.ProcessId}.log"));
        for (int i = 0; i <= 4; i++)
            Assert.Equal(i >= threshold, text.Contains($"message-{i}", StringComparison.Ordinal));
    }

    /// <summary>Rotate by UTC day and expire only recognized old logs.</summary>
    [Fact]
    public void RotatesAtUtcMidnightAndExpiresOnlyDatedOakLogsOlderThanFourteenDays()
    {
        string expired = FilePath("oak-20251217-123.log");
        string boundary = FilePath("oak-20251218-456.log");
        string[] unrelated = ["other-20200101-123.log", "oak-20200101-notpid.log",
            "oak-20200101-123.log.bak", "oak-20200231-123.log"];
        File.WriteAllText(expired, "");
        File.WriteAllText(boundary, "");
        foreach (var name in unrelated) File.WriteAllText(FilePath(name), "");

        using var log = new EditorLog(directory.FullName, utcNow: () => now);
        log.Write(1, "before midnight");
        Assert.False(File.Exists(expired));
        Assert.True(File.Exists(boundary));

        now = now.AddSeconds(1);
        log.Write(1, "after midnight");
        Assert.False(File.Exists(boundary));
        foreach (var name in unrelated) Assert.True(File.Exists(FilePath(name)));
        var first = ReadActive(FilePath($"oak-20260101-{Environment.ProcessId}.log"));
        Assert.Contains("before midnight", first);
        Assert.DoesNotContain("after midnight", first);
        Assert.Contains("after midnight", ReadActive(FilePath($"oak-20260102-{Environment.ProcessId}.log")));
    }

    /// <summary>Keep logging failures off the editing path.</summary>
    [Fact]
    public void UnwritableLogDoesNotInterruptTheEditor()
    {
        var path = FilePath($"oak-20260101-{Environment.ProcessId}.log");
        Directory.CreateDirectory(path);
        using var log = new EditorLog(directory.FullName, utcNow: () => now);
        log.Write(4, "cannot open a directory as a file");
        Assert.True(Directory.Exists(path));
    }
}
