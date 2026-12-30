using Quercus;

namespace Oak.Application;

/// <summary>SQLite handles page consistency, including WAL. Only Quercus interprets the project schema.</summary>
public sealed partial class LibrarySnapshot : IDisposable
{
    private readonly DirectoryInfo folder;
    private readonly string copy;
    private bool disposed, listed;
    public IReadOnlyList<LibraryEntry> Projects { get; }
    public IReadOnlyList<long?> Modified { get; }

    /// <summary>Open the isolated library view and retain its resources for indexed reads.</summary>
    private LibrarySnapshot(string path, CancellationToken cancel, IProgress<int>? remainingPages)
    {
        cancel.ThrowIfCancellationRequested();
        string absolute = Path.GetFullPath(path);
        if (!File.Exists(absolute)) throw new FileNotFoundException("Library not found", absolute);
        folder = CreateCopy(absolute, cancel, remainingPages,
            () => Directory.CreateTempSubdirectory("oak-library-copy-"));
        copy = Path.Combine(folder.FullName, "library.db");
        try
        {
            cancel.ThrowIfCancellationRequested();
            listed = true;
            var rows = EditorSession.ListLibraryRows(copy, cancel);
            var projects = new List<LibraryEntry>(rows.Count);
            var modified = new List<long?>(rows.Count);
            foreach (var row in rows)
            {
                projects.Add(row.Entry);
                modified.Add(row.Modified);
            }
            Projects = projects.AsReadOnly();
            Modified = modified.AsReadOnly();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Prepare the SQLite snapshot off the caller’s thread with cancellation and page
    /// progress.</summary>
    public static Task<LibrarySnapshot> CreateAsync(string path, CancellationToken cancel = default,
        IProgress<int>? remainingPages = null) =>
        Task.Run(() => new LibrarySnapshot(path, cancel, remainingPages), cancel);

    /// <summary>Read project bytes by index within this snapshot’s stable listing.</summary>
    public byte[] ReadProject(int index, CancellationToken cancel = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancel.ThrowIfCancellationRequested();
        using var source = EditorSession.OpenLibraryProject(copy, Projects[index].Uuid);
        cancel.ThrowIfCancellationRequested();
        return source.CaptureOve();
    }

    /// <summary>Resolve project metadata against the same listing that supplied the index.</summary>
    public LibraryDetails Details(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return EditorSession.ReadLibraryDetails(copy, Projects[index].Uuid);
    }

    /// <summary>Read the revision to use when checking for a conflicting save.</summary>
    public LibraryRevision Revision(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return EditorSession.ReadLibraryRevision(copy, Projects[index].Uuid);
    }

    /// <summary>Write a project copy from the snapshot without changing the live library.</summary>
    public void ExportProject(int index, string path)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EditorSession.ExportLibraryEntry(copy, Projects[index].Uuid, path);
    }

    /// <summary>Release the native listing before retiring its backing snapshot.</summary>
    public void Dispose()
    {
        if (disposed) return;
        try { if (listed) EditorSession.CloseLibraryCopy(copy); }
        finally
        {
            folder.Delete(true);
            disposed = true;
        }
    }

    // Some temporary directories permit the database file but block SQLite's
    // journal. Retry only disposable snapshots, never a user-selected backup.
    internal static DirectoryInfo CreateCopy(string source, CancellationToken cancel,
        IProgress<int>? progress, Func<DirectoryInfo> temporary, string? cache = null)
    {
        DirectoryInfo Copy(DirectoryInfo dir)
        {
            try
            {
                Backup(source, Path.Combine(dir.FullName, "library.db"), cancel, progress);
                return dir;
            }
            catch
            {
                dir.Delete(true);
                throw;
            }
        }

        DirectoryInfo dir;
        try { dir = temporary(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return InCache();
        }
        try { return Copy(dir); }
        catch (BackupDestinationException) { return InCache(); }

        // Keep project contents private even if XDG_CACHE_HOME is shared.
        DirectoryInfo InCache()
        {
            cancel.ThrowIfCancellationRequested();
            string path = Path.Combine(cache ?? OakPaths.Current.Cache, $"oak-library-copy-{Guid.NewGuid():N}");
            return Copy(OperatingSystem.IsWindows() ? Directory.CreateDirectory(path)
                : Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        }
    }

    /// <summary>Use the engine's bundled SQLite for snapshots, migrations and durable backups.</summary>
    internal static void Backup(string path, string target, CancellationToken cancel, IProgress<int>? remainingPages)
        => EditorSession.BackupLibrary(path, target, cancel, remainingPages);
}
