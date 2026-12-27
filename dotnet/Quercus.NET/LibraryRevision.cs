namespace Quercus;

/// <summary>Read from the exact same SQLite snapshot as the project. The
/// row ID distinguishes deletion followed by reinsertion of the same UUID.</summary>
public readonly record struct LibraryRevision(string Uuid, long Row, long Sequence);

public sealed unsafe partial class EditorSession
{
    /// <summary>Only set the current writer process's in-memory snapshot
    /// policy. Do not load or save global engine configuration.</summary>
    public static void ConfigureSnapshotInterval(int seconds)
    {
        if (seconds is < 0 or > 86400) throw new ArgumentOutOfRangeException(nameof(seconds));
        fixed (byte* group = "Storage"u8, key = "SnapshotIntervalSec"u8)
            if (Native.core_config_set_int64(group, 7, key, (nuint)"SnapshotIntervalSec"u8.Length, seconds) == 0)
                throw new IOException("Cannot configure library snapshots");
    }

    /// <summary>Read a specific library revision by project UUID.</summary>
    public static LibraryRevision ReadLibraryRevision(string copy, string uuid)
    {
        byte[] uri = LibraryUri(copy), key = Utf8.GetBytes(uuid);
        long row = 0;
        if (!IsLibraryRoot(copy)) throw new InvalidDataException("Missing project library");
        fixed (byte* root = uri, id = key)
        {
            long seq = Native.storage_library_revision(root, (nuint)uri.Length, id, (nuint)key.Length, &row);
            if (seq < 0 || row <= 0) throw new LibraryOperationException(seq < 0 ? (int)seq : LibraryDeleteFeedback.StateCode,
                $"Cannot read library revision ({seq})");
            return new(uuid, row, seq);
        }
    }

    /// <summary>Commit only if all three identifiers still match. The caller
    /// must never retry by reading a newer token for the same stale snapshot.</summary>
    public long CommitLibrary(string path, LibraryRevision expected, Action verify) =>
        CommitLibraryCore(path, expected, verify, null);

    /// <summary>Commit a checkpoint under the writer lease.</summary>
    public long CommitLeased(string path, LibraryRevision expected, Action verify, Guid session)
    {
        if (session == Guid.Empty) throw new ArgumentException(nameof(session));
        return CommitLibraryCore(path, expected, verify, Utf8.GetBytes(session.ToString("N")));
    }

    /// <summary>Submit project bytes and expected revision together to detect concurrent changes.</summary>
    private long CommitLibraryCore(string path, LibraryRevision expected, Action verify, byte[]? token)
    {
        CheckAccess();
        if (expected.Row <= 0 || expected.Sequence < 0 || !Guid.TryParse(expected.Uuid, out _))
            throw new ArgumentException("Invalid library revision");
        byte[] uri = LibraryUri(path), key = Utf8.GetBytes(expected.Uuid);
        if (!IsLibraryRoot(path)) throw new InvalidDataException("Missing project library");
        lock (renderLock)
        fixed (byte* root = uri, id = key, writer = token)
        {
            verify();
            long seq = token != null
                ? Native.storage_library_save_leased(project, root, (nuint)uri.Length, id, (nuint)key.Length,
                    expected.Row, expected.Sequence, writer, (nuint)token.Length)
                : Native.storage_library_save_at(project, root, (nuint)uri.Length, id, (nuint)key.Length,
                expected.Row, expected.Sequence);
            if (seq < 0) throw new LibraryOperationException((int)seq, $"Library write rejected ({seq})");
            return seq;
        }
    }
}
