using System.Runtime.InteropServices;

internal sealed partial class WalFixture : IDisposable
{
    private readonly nint connection;

    internal WalFixture(string path)
    {
        if (sqlite3_open(path, out connection) != 0 ||
            sqlite3_exec(connection, "PRAGMA journal_mode=WAL; BEGIN; SELECT count(*) FROM sqlite_master;", 0, 0, 0) != 0)
        {
            Dispose();
            throw new IOException("Cannot hold a WAL reader");
        }
    }

    // Use a new read transaction, since the fixture deliberately pins an
    // earlier WAL version for the backup test.
    internal static long LatestSnapshot(string path, long row)
    {
        using var reader = new WalFixture(path);
        string query = FormattableString.Invariant($"SELECT max(command_seq) FROM snapshots WHERE project_id={row}");
        if (sqlite3_prepare_v2(reader.connection, query, -1, out var statement, 0) != 0)
            throw new IOException("Cannot inspect snapshots");
        try
        {
            if (sqlite3_step(statement) != 100) throw new IOException("Cannot read snapshot sequence");
            return sqlite3_column_int64(statement, 0);
        }
        finally { sqlite3_finalize(statement); }
    }

    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_prepare_v2(nint db, string sql, int size, out nint stmt, nint tail);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_step(nint stmt);
    [LibraryImport("sqlite3")]
    private static partial long sqlite3_column_int64(nint stmt, int column);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_finalize(nint stmt);

    public void Dispose() => sqlite3_close_v2(connection);

    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_open(string path, out nint db);
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_exec(nint db, string sql, nint callback, nint arg, nint error);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_close_v2(nint db);
}
