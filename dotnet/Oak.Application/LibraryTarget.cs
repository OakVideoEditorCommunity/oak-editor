using Microsoft.Win32.SafeHandles;

namespace Oak.Application;

/// <summary>Keep the identity of the library selected in the manager, even
/// after we detach the editing session and close the temporary read copy.</summary>
public sealed class LibraryTarget : IDisposable
{
    private readonly SafeFileHandle? original;
    public bool Remote => original == null;
    private readonly string? endpoint;
    private bool disposed;

    // Display only a redacted label. The full connection is sent down an
    // anonymous pipe to a short-lived worker, never a command-line argument.
    /// <summary>Serialize the target location for the library operation while its identity is still
    /// pinned.</summary>
    public void WriteLocation(BinaryWriter stream)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        stream.Write(endpoint ?? Path);
    }

    /// <summary>Bind a remote library to its engine connection URI.</summary>
    public LibraryTarget(PostgresLibrary connection)
    {
        endpoint = connection.EngineUri;
        Path = connection.ToString();
    }

    public string Path { get; }

    /// <summary>Pin the local database identity alongside the absolute path.</summary>
    public LibraryTarget(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        original = ProjectFileIdentity.Pin(Path);
    }

    public (ulong Volume, ulong File) Identity => original == null ? default : ProjectFileIdentity.Id(original);

    /// <summary>Reject a different file occupying the expected database path.</summary>
    public static void VerifyExpected(string path, (ulong Volume, ulong File) expected)
    {
        using var current = ProjectFileIdentity.Pin(path);
        if (ProjectFileIdentity.Id(current) != expected)
            throw new IOException("The library was replaced during transfer");
    }

    /// <summary>Check that the target still identifies the original library before use.</summary>
    public void Verify()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (original == null) return;
        using var current = ProjectFileIdentity.Pin(Path);
        if (!ProjectFileIdentity.Same(original, current))
            throw new IOException("The library was replaced. Open it again before writing.");
    }

    /// <summary>Create a local backup under the supplied root, leaving remote backups to the database
    /// service.</summary>
    public Task<string> BackupAsync(string root) => BackupAsync(root, default);

    public async Task<string> BackupAsync(string root, CancellationToken cancel)
    {
        if (Remote) throw new InvalidOperationException("Use a project backup for a remote library");
        Verify();
        Directory.CreateDirectory(root);
        string file = System.IO.Path.Combine(root, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (new FileStream(file, options)) { }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            await Task.Run(() => LibrarySnapshot.Backup(Path, file, timeout.Token, null));
            using var check = await LibrarySnapshot.CreateAsync(file, timeout.Token);
            Verify();
            return file;
        }
        catch
        {
            File.Delete(file);
            throw;
        }
    }

    /// <summary>Release the local identity pin and prevent subsequent operations.</summary>
    public void Dispose()
    {
        disposed = true;
        original?.Dispose();
    }
}
