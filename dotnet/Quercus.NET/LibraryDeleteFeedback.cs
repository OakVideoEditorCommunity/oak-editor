namespace Quercus;

/// <summary>Native storage rejection carrying its QUERCUSSTORAGE_E_* code. The message never contains the library URI.</summary>
public sealed class LibraryOperationException(int code, string message) : IOException(
    code == LibrarySchemaFeedback.SchemaCode ? "Incompatible remote project library schema" : message)
{
    public int Code { get; } = code;
}

public enum WriterLeasePresence { Absent, Held, Unknown }
public enum LibraryDeleteFailure { Failed, Locked, Stale }

public static class LibraryDeleteFeedback
{
    // QUERCUSSTORAGE_E_STATE and QUERCUSSTORAGE_E_NOT_FOUND from quercus-storage.
    public const int StateCode = -100002;
    public const int NotFoundCode = -100003;

    public const int LockedExitCode = 2;
    public const int StaleExitCode = 3;

    /// <summary>Classify a library removal failure for the project manager.</summary>
    public static LibraryDeleteFailure ClassifyFailure(int code, Func<WriterLeasePresence> probeLease)
    {
        ArgumentNullException.ThrowIfNull(probeLease);
        // delete_at checks the lease guard before matching name/row/revision, so
        // E_NOT_FOUND means the row was missing or stale without an active lease.
        if (code == NotFoundCode) return LibraryDeleteFailure.Stale;
        if (code != StateCode) return LibraryDeleteFailure.Failed;
        WriterLeasePresence presence;
        try { presence = probeLease(); }
        catch (Exception) { presence = WriterLeasePresence.Unknown; }
        return presence switch
        {
            WriterLeasePresence.Held => LibraryDeleteFailure.Locked,
            WriterLeasePresence.Absent => LibraryDeleteFailure.Stale,
            _ => LibraryDeleteFailure.Failed
        };
    }

    /// <summary>Encode the removal outcome across the helper process boundary.</summary>
    public static int ExitCode(LibraryDeleteFailure failure) => failure switch
    {
        LibraryDeleteFailure.Locked => LockedExitCode,
        LibraryDeleteFailure.Stale => StaleExitCode,
        _ => 1
    };

    /// <summary>Map a helper exit status back to user-facing removal feedback.</summary>
    public static string? MessageForExitCode(int exitCode, Func<string, string, string> local)
    {
        ArgumentNullException.ThrowIfNull(local);
        return exitCode switch
        {
            LockedExitCode => local("此项目正在被编辑，请先关闭项目再删除。",
                "This project is open for editing. Close the project before deleting it."),
            StaleExitCode => local("项目版本已过期或已被更改，删除未执行。请刷新项目库后重试。",
                "The project version is stale or has changed. Delete was not performed. Refresh the library and try again."),
            _ => null
        };
    }
}
