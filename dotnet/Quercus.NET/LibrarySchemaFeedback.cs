namespace Quercus;

/// <summary>QUERCUSSTORAGE_E_SCHEMA from quercus-storage. The engine validates the
/// PostgreSQL schema read-only on every connection; this code means the schema is
/// missing or incompatible. The client must never migrate a remote library.</summary>
public static class LibrarySchemaFeedback
{
    public const int SchemaCode = -100010;
    // Unix exit statuses are 8-bit. The library worker translates SchemaCode into
    // this exit code so the main window can recognize the exact failure.
    public const int SchemaExitCode = 4;

    /// <summary>Distinguish an incompatible library schema from an ordinary operation failure.</summary>
    public static bool IsSchemaFailure(LibraryOperationException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code == SchemaCode;
    }
}
