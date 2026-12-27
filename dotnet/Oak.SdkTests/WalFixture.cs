using System.Runtime.InteropServices;

internal sealed partial class WalFixture : IDisposable
{
    private readonly nint connection;

    /// <summary>Open a SQLite fixture for write-ahead log checks.</summary>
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
    /// <summary>Query the latest stored snapshot.</summary>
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

    /// <summary>Prepare a statement for the fixture database.</summary>
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_prepare_v2(nint db, string sql, int size, out nint stmt, nint tail);
    /// <summary>Advance to the next result row.</summary>
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_step(nint stmt);
    /// <summary>Read a signed snapshot counter.</summary>
    [LibraryImport("sqlite3")]
    private static partial long sqlite3_column_int64(nint stmt, int column);
    /// <summary>Release the prepared statement.</summary>
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_finalize(nint stmt);

    /// <summary>Close fixture resources at the end of the test.</summary>
    public void Dispose() => sqlite3_close_v2(connection);

    /// <summary>Open a native SQLite database handle.</summary>
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_open(string path, out nint db);
    /// <summary>Execute setup SQL against the fixture.</summary>
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_exec(nint db, string sql, nint callback, nint arg, nint error);
    /// <summary>Close the SQLite connection after outstanding statements finish.</summary>
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_close_v2(nint db);
}
