using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Oak.Application.Tests;

public sealed class ProjectFileIdentityEdgeTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ProjectFileIdentityEdgeTests-" + Guid.NewGuid().ToString("N"));

    public ProjectFileIdentityEdgeTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string PathIn(string name) => Path.Combine(_root, name);

    private string CreateFile(string name, string contents)
    {
        string path = PathIn(name);
        File.WriteAllText(path, contents);
        return path;
    }

#pragma warning disable SYSLIB1054
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkNative(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string existingPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);
#pragma warning restore SYSLIB1054

    private static void CreateHardLink(string existingPath, string newPath)
    {
        if (LinkNative(existingPath, newPath) != 0)
            throw new IOException($"Cannot create hard link ({Marshal.GetLastPInvokeError()})");
    }

    [Fact]
    public void Pin_FileThroughRelativeSymlink_MatchesTargetIdentity()
    {
        if (OperatingSystem.IsWindows()) return;

        string target = CreateFile("target.dat", "project contents");
        string link = PathIn("relative-link.dat");
        File.CreateSymbolicLink(link, Path.GetFileName(target));

        using var targetHandle = ProjectFileIdentity.Pin(target);
        using var linkHandle = ProjectFileIdentity.Pin(link);

        Assert.True(ProjectFileIdentity.Same(targetHandle, linkHandle));
        Assert.Equal(ProjectFileIdentity.Id(targetHandle), ProjectFileIdentity.Id(linkHandle));
    }

    [Fact]
    public void Pin_FileThroughSymlinkedDirectory_MatchesCanonicalIdentity()
    {
        if (OperatingSystem.IsWindows()) return;

        string realDirectory = PathIn("real");
        Directory.CreateDirectory(realDirectory);
        string target = Path.Combine(realDirectory, "file.dat");
        File.WriteAllText(target, "project contents");
        string aliasDirectory = PathIn("alias");
        Directory.CreateSymbolicLink(aliasDirectory, realDirectory);

        using var directHandle = ProjectFileIdentity.Pin(target);
        using var aliasHandle = ProjectFileIdentity.Pin(Path.Combine(aliasDirectory, "file.dat"));

        Assert.True(ProjectFileIdentity.Same(directHandle, aliasHandle));
    }

    [Fact]
    public void Pin_HardLink_MatchesOriginalIdentity()
    {
        if (OperatingSystem.IsWindows()) return;

        string original = CreateFile("original.dat", "project contents");
        string alias = PathIn("hard-link.dat");
        CreateHardLink(original, alias);

        using var originalHandle = ProjectFileIdentity.Pin(original);
        using var aliasHandle = ProjectFileIdentity.Pin(alias);

        Assert.True(ProjectFileIdentity.Same(originalHandle, aliasHandle));
        Assert.Equal(ProjectFileIdentity.Id(originalHandle), ProjectFileIdentity.Id(aliasHandle));
    }

    [Fact]
    public void Pin_DifferentFilesWithSameContents_HaveDifferentIdentity()
    {
        string first = CreateFile("first.dat", "project contents");
        string second = CreateFile("second.dat", "project contents");

        using var firstHandle = ProjectFileIdentity.Pin(first);
        using var secondHandle = ProjectFileIdentity.Pin(second);

        Assert.False(ProjectFileIdentity.Same(firstHandle, secondHandle));
        Assert.NotEqual(ProjectFileIdentity.Id(firstHandle), ProjectFileIdentity.Id(secondHandle));
    }

    [Fact]
    public void Pin_AfterSymlinkRetarget_KeepsPreviouslyOpenedTargetIdentity()
    {
        if (OperatingSystem.IsWindows()) return;

        string first = CreateFile("first.dat", "one");
        string second = CreateFile("second.dat", "two");
        string link = PathIn("link.dat");
        File.CreateSymbolicLink(link, Path.GetFileName(first));

        using var pinnedFirst = ProjectFileIdentity.Pin(link);

        File.Delete(link);
        File.CreateSymbolicLink(link, Path.GetFileName(second));
        using var pinnedSecond = ProjectFileIdentity.Pin(link);

        using var directFirst = ProjectFileIdentity.Pin(first);
        using var directSecond = ProjectFileIdentity.Pin(second);

        Assert.True(ProjectFileIdentity.Same(pinnedFirst, directFirst));
        Assert.True(ProjectFileIdentity.Same(pinnedSecond, directSecond));
        Assert.False(ProjectFileIdentity.Same(pinnedFirst, pinnedSecond));
    }

    [Fact]
    public void Pin_DeletedAndRecreatedPath_HasDifferentIdentityFromPinnedHandle()
    {
        if (OperatingSystem.IsWindows()) return; // Windows can retain a delete-pending directory entry.
        string path = CreateFile("replaced.dat", "original");
        using var original = ProjectFileIdentity.Pin(path);
        var originalId = ProjectFileIdentity.Id(original);

        File.Delete(path);
        File.WriteAllText(path, "replacement");
        using var replacement = ProjectFileIdentity.Pin(path);
        var replacementId = ProjectFileIdentity.Id(replacement);

        Assert.False(ProjectFileIdentity.Same(original, replacement));
        Assert.NotEqual(originalId, replacementId);
        Assert.NotEqual(0UL, originalId.File);
        Assert.NotEqual(0UL, replacementId.File);
        Assert.Equal(originalId, ProjectFileIdentity.Id(original));
    }

    [Fact]
    public void Pin_DanglingSymlink_ThrowsIOException()
    {
        if (OperatingSystem.IsWindows()) return;

        string link = PathIn("dangling.dat");
        File.CreateSymbolicLink(link, "missing-target.dat");

        Assert.ThrowsAny<IOException>(() =>
        {
            using var handle = ProjectFileIdentity.Pin(link);
        });
    }

    [Fact]
    public void Pin_ReadOnlyFile_Succeeds()
    {
        string path = CreateFile("readonly.dat", "project contents");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead);

        using var handle = ProjectFileIdentity.Pin(path);

        Assert.False(handle.IsInvalid);
        Assert.NotEqual(0UL, ProjectFileIdentity.Id(handle).File);
    }

    [Fact]
    public void Id_InvalidHandle_ThrowsIOException()
    {
        using var invalid = new SafeFileHandle(new IntPtr(-1), ownsHandle: false);

        Assert.Throws<IOException>(() =>
        {
            _ = ProjectFileIdentity.Id(invalid);
        });
    }
}
