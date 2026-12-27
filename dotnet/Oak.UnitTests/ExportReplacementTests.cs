using Oak.Application;
using Quercus;
using Xunit;

public sealed class ExportReplacementTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    /// <summary>Remove temporary replacement targets.</summary>
    public void Dispose() => directory.Delete(true);

    /// <summary>Bind overwrite approval to the confirmed file.</summary>
    [Fact]
    public void ApprovalOnlyAppliesToTheDisplayedTarget()
    {
        var file = Path.Combine(directory.FullName, "字幕.srt");
        var other = Path.Combine(directory.FullName, "other.srt");
        File.WriteAllText(file, "before");
        File.WriteAllText(other, "before");
        var approved = new ExportReplacement(file);
        Assert.Throws<IOException>(() => SubtitleFiles.WriteNew(file, "new"));
        Assert.Throws<IOException>(() => SubtitleFiles.WriteNew(other, "new", replacement: approved));
        Assert.Throws<OperationCanceledException>(() => SubtitleFiles.WriteNew(file, "new", new(true), approved));
        Assert.Equal("before", File.ReadAllText(file));
        Assert.Equal("before", File.ReadAllText(other));
        SubtitleFiles.WriteNew(file, "confirmed", replacement: approved);
        Assert.Equal("confirmed", File.ReadAllText(file));
        Assert.Equal(2, directory.GetFileSystemInfos().Length);
    }

    /// <summary>Invalidate confirmation after replacement or removal.</summary>
    [Fact]
    public void ChangedOrMissingFileInvalidatesApproval()
    {
        var path = Path.Combine(directory.FullName, "title.ass");
        File.WriteAllText(path, "first");
        var approved = new ExportReplacement(path);
        File.WriteAllText(path, "unexpected external edit");
        Assert.Throws<IOException>(() => SubtitleFiles.WriteNew(path, "replace", replacement: approved));
        Assert.Equal("unexpected external edit", File.ReadAllText(path));
        File.Delete(path);
        Assert.Throws<IOException>(() => SubtitleFiles.WriteNew(path, "replace", replacement: approved));
        Assert.Throws<IOException>(() => new ExportReplacement(path));
        Assert.Throws<IOException>(() => new ExportReplacement(directory.FullName));
        Assert.Empty(directory.GetFileSystemInfos());
    }

    /// <summary>Protect newly arrived files and cancelled exports.</summary>
    [Fact]
    public void LateCancellationAndUnapprovedArrivalNeverReplace()
    {
        var staged = Path.Combine(directory.FullName, "pending.mp4");
        var path = Path.Combine(directory.FullName, "existing.mp4");
        File.WriteAllText(staged, "complete");
        File.WriteAllText(path, "original");
        Assert.Throws<IOException>(() => ExportReplacement.Publish(staged, path, null, default));
        var approved = new ExportReplacement(path);
        Assert.Throws<OperationCanceledException>(() => ExportReplacement.Publish(staged, path, approved, new(true)));
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Equal("complete", File.ReadAllText(staged));
    }
}
