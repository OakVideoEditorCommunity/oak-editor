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

    private LibrarySnapshot(string path, CancellationToken cancel, IProgress<int>? remainingPages)
    {
        cancel.ThrowIfCancellationRequested();
        string absolute = Path.GetFullPath(path);
        if (!File.Exists(absolute)) throw new FileNotFoundException("Library not found", absolute);
        folder = Directory.CreateTempSubdirectory("oak-library-copy-");
        copy = Path.Combine(folder.FullName, "library.db");
        try
        {
            Backup(absolute, copy, cancel, remainingPages);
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

    public static Task<LibrarySnapshot> CreateAsync(string path, CancellationToken cancel = default,
        IProgress<int>? remainingPages = null) =>
        Task.Run(() => new LibrarySnapshot(path, cancel, remainingPages), cancel);

    public byte[] ReadProject(int index, CancellationToken cancel = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancel.ThrowIfCancellationRequested();
        using var source = EditorSession.OpenLibraryProject(copy, Projects[index].Uuid);
        cancel.ThrowIfCancellationRequested();
        return source.CaptureOve();
    }

    public LibraryDetails Details(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return EditorSession.ReadLibraryDetails(copy, Projects[index].Uuid);
    }

    public LibraryRevision Revision(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return EditorSession.ReadLibraryRevision(copy, Projects[index].Uuid);
    }

    public void ExportProject(int index, string path)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EditorSession.ExportLibraryEntry(copy, Projects[index].Uuid, path);
    }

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

    private const int ReadOnly = 1, ReadWriteCreate = 2 | 4, Done = 101;
    internal static void Backup(string path, string target, CancellationToken cancel, IProgress<int>? remainingPages)
    {
        int result = sqlite3_open_v2(path, out var source, ReadOnly, 0);
        try
        {
            if (result != 0) throw new IOException($"Cannot read database ({result})");
            result = sqlite3_open_v2(target, out var dest, ReadWriteCreate, 0);
            try
            {
                if (result != 0) throw new IOException($"Cannot create database copy ({result})");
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
                if (result != Done || finished != 0) throw new IOException($"SQLite backup failed ({result}, {finished})");
                // A standalone backup must reopen read-only even on systems
                // that cannot create WAL sidecars for read-only connections.
                // Never change the source library's journal mode.
                result = sqlite3_exec(dest, "PRAGMA main.journal_mode=DELETE", 0, 0, 0);
                if (result != 0) throw new IOException($"Cannot finalize standalone backup ({result})");
            }
            finally { sqlite3_close_v2(dest); }
        }
        finally { sqlite3_close_v2(source); }
    }

    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_open_v2(string path, out nint db, int flags, nint vfs);
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_exec(nint db, string sql, nint callback, nint data, nint error);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_close_v2(nint db);
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sqlite3_backup_init(nint destination, string to, nint source, string from);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_backup_step(nint backup, int pages);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_backup_remaining(nint backup);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_backup_finish(nint backup);
}
