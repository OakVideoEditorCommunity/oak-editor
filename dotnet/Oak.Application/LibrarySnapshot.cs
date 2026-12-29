using Quercus;
using System.Runtime.InteropServices;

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

    [LibraryImport("sqlite3")]
    private static partial nint sqlite3_errmsg(nint db);

    private const int ReadOnly = 1, ReadWrite = 2, ReadWriteCreate = ReadWrite | 4, Done = 101;
    private const int CannotOpen = 14, ReadOnlyError = 8;

    private sealed class DestinationUnavailable(string message) : IOException(message);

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
        catch (DestinationUnavailable) { return InCache(); }

        // Keep project contents private even if XDG_CACHE_HOME is shared.
        DirectoryInfo InCache()
        {
            cancel.ThrowIfCancellationRequested();
            string path = Path.Combine(cache ?? OakPaths.Current.Cache, $"oak-library-copy-{Guid.NewGuid():N}");
            return Copy(OperatingSystem.IsWindows() ? Directory.CreateDirectory(path)
                : Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        }
    }

    // Opening the file alone does not touch the WAL. Start a read transaction
    // before opening the destination so a sidecar error identifies the source.
    // A writable handle can initialize missing WAL state on some SQLite VFSes.
    // Never create the source or bypass locking with immutable=1.
    private static nint OpenSource(string path)
    {
        int flags = ReadOnly;
        while (true)
        {
            int result = sqlite3_open_v2(path, out var db, flags, 0);
            try
            {
                if (result == 0)
                    result = sqlite3_exec(db, "BEGIN; PRAGMA main.schema_version;", 0, 0, 0);
                if (result == 0) return db;
                if (flags == ReadOnly && (result & 255) is CannotOpen or ReadOnlyError)
                {
                    flags = ReadWrite;
                    sqlite3_close_v2(db);
                    continue;
                }
                throw Failure(db, result, "read the library or its WAL files", path, source: true);
            }
            catch
            {
                sqlite3_close_v2(db);
                throw;
            }
        }
    }

    // Capture the connection error before closing it, including the specific
    // directory that may need permission changes.
    private static IOException Failure(nint db, int result, string action, string path, bool source = false)
    {
        string? reason = db == 0 ? null : Marshal.PtrToStringUTF8(sqlite3_errmsg(db));
        string message = $"Cannot {action}: {path} (SQLite {result}: {reason})";
        return !source && (result & 255) is CannotOpen or ReadOnlyError
            ? new DestinationUnavailable(message) : new IOException(message);
    }

    /// <summary>Copy committed SQLite pages through the online backup API so WAL contents are
    /// included.</summary>
    internal static void Backup(string path, string target, CancellationToken cancel, IProgress<int>? remainingPages)
    {
        cancel.ThrowIfCancellationRequested();
        var source = OpenSource(path);
        try
        {
            int result = sqlite3_open_v2(target, out var dest, ReadWriteCreate, 0);
            try
            {
                if (result != 0) throw Failure(dest, result, "create the library backup", target);
                var backup = sqlite3_backup_init(dest, "main", source, "main");
                if (backup == 0) throw new IOException("Cannot initialize SQLite backup");
                int finished;
                try
                {
                    do
                    {
                        cancel.ThrowIfCancellationRequested();
                        result = sqlite3_backup_step(backup, 256);
                        if (result is 0 or Done) remainingPages?.Report(sqlite3_backup_remaining(backup));
                    } while (result == 0);
                }
                finally { finished = sqlite3_backup_finish(backup); }
                if (result != Done || finished != 0)
                    throw Failure(dest, finished != 0 ? finished : result, "write the library backup", target);
                // A standalone backup must reopen read-only even on systems
                // that cannot create WAL sidecars for read-only connections.
                // Never change the source library's journal mode.
                result = sqlite3_exec(dest, "PRAGMA main.journal_mode=DELETE", 0, 0, 0);
                if (result != 0) throw Failure(dest, result, "finalize the library backup", target);
            }
            finally { sqlite3_close_v2(dest); }
        }
        finally { sqlite3_close_v2(source); }
    }

    /// <summary>Open a SQLite connection with explicit flags and return its native status separately from
    /// the handle.</summary>
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_open_v2(string path, out nint db, int flags, nint vfs);
    /// <summary>Execute connection setup SQL using UTF-8 text.</summary>
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_exec(nint db, string sql, nint callback, nint data, nint error);
    /// <summary>Release a SQLite connection after its backup operations finish.</summary>
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_close_v2(nint db);
    /// <summary>Start a page copy between named databases on two open connections.</summary>
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sqlite3_backup_init(nint destination, string to, nint source, string from);
    /// <summary>Advance the online backup by a bounded page count so cancellation can be
    /// observed.</summary>
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_backup_step(nint backup, int pages);
    /// <summary>Report pages still outstanding rather than bytes transferred.</summary>
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_backup_remaining(nint backup);
    /// <summary>End the backup and surface any deferred SQLite write failure.</summary>
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_backup_finish(nint backup);
}
