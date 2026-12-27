namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Inspect only the library schema. Does not create or migrate the file.</summary>
    public static bool IsLibrary(string path)
    {
        var bytes = Utf8.GetBytes(Path.GetFullPath(path));
        fixed (byte* p = bytes)
            return Native.storage_is_sqlite_library(p, (nuint)bytes.Length) != 0;
    }

    // Remote library access is explicit. A local picker path is always
    // absolute and must still pass the SQLite schema probe.
    /// <summary>Recognize the engine’s PostgreSQL URI prefix before interpreting a path.</summary>
    internal static bool IsPostgres(string value) =>
        value.StartsWith("quercusdb+pg://", StringComparison.Ordinal);

    /// <summary>Accept both remote endpoints and local library roots.</summary>
    internal static bool IsLibraryRoot(string value) => IsPostgres(value) || IsLibrary(value);

    /// <summary>Preserve remote connection syntax while converting local paths to engine storage
    /// identifiers.</summary>
    internal static byte[] LibraryUri(string path)
    {
        if (IsPostgres(path)) return Utf8.GetBytes(path);
        var absolute = Path.GetFullPath(path);
        if (absolute.Contains('?')) throw new ArgumentException("Ambiguous library path", nameof(path));
        return Utf8.GetBytes("quercusdb+sqlite://" + absolute);
    }

    /// <summary>Open an existing project by UUID in an explicit working copy.
    /// The engine may migrate the database, so supply a backed-up copy.</summary>
    public static EditorSession OpenLibraryProject(string path, string uuid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        if (uuid.IndexOfAny(['?', '&', '#', '\0']) >= 0)
            throw new ArgumentException("Ambiguous project identifier", nameof(uuid));
        var uri = LibraryUri(path);
        if (!IsLibraryRoot(path)) throw new InvalidDataException("Expected an existing Quercus library");
        var id = Utf8.GetBytes(uuid);
        int status = 0;
        fixed (byte* root = uri, row = id)
        {
            nint address = Native.editor_open_project_from_library_uri(root, (nuint)uri.Length,
                row, (nuint)id.Length, &status);
            return new(address, status);
        }
    }
}

public readonly record struct LibraryEntry(string Uuid, string Name);

public sealed unsafe partial class EditorSession
{
    /// <summary>Release the cached connection for a private SQLite working copy.
    /// Close all associated projects first. Never call this on a live library.</summary>
    public static void CloseLibraryCopy(string path)
    {
        if (IsPostgres(path)) throw new ArgumentException("Expected a local SQLite copy");
        var uri = LibraryUri(path);
        fixed (byte* root = uri)
        {
            int result = Native.storage_close_sqlite_copy(root, (nuint)uri.Length);
            if (result != 0) throw new IOException($"Cannot close library copy ({result})");
        }
    }

    /// <summary>The storage backend may migrate the file. List only an isolated working copy.</summary>
    public static IReadOnlyList<LibraryEntry> ListLibraryCopy(string path, CancellationToken cancel = default)
    {
        var rows = ListLibraryRows(path, cancel);
        var entries = new List<LibraryEntry>(rows.Count);
        foreach (var row in rows) entries.Add(row.Entry);
        return entries.AsReadOnly();
    }

    /// <summary>Read project metadata and optional modification times for the library browser.</summary>
    public static IReadOnlyList<(LibraryEntry Entry, long? Modified)> ListLibraryRows(
        string path, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (!IsLibraryRoot(path)) throw new InvalidDataException("Expected an existing Quercus library");
        var uri = LibraryUri(path);
        var buffer = new byte[65536];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            int size;
            fixed (byte* root = uri, output = buffer)
                size = Native.storage_library_list_json(root, (nuint)uri.Length, output, (nuint)buffer.Length);
            // A negative size is a QUERCUSSTORAGE_E_* code, e.g. the read-only
            // schema validation failure on a PostgreSQL connection.
            if (size < 0) throw new LibraryOperationException(size, $"Cannot list projects ({size})");
            if (size >= buffer.Length)
            {
                buffer = new byte[checked(size + 1)];
                continue;
            }
            cancel.ThrowIfCancellationRequested();
            using var json = System.Text.Json.JsonDocument.Parse(buffer.AsMemory(0, size));
            var entries = new List<(LibraryEntry Entry, long? Modified)>();
            foreach (var row in json.RootElement.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                var uuid = row.GetProperty("uuid").GetString();
                var name = row.GetProperty("name").GetString();
                if (string.IsNullOrEmpty(uuid) || name == null) throw new InvalidDataException("Invalid library entry");
                long? modified = null;
                if (row.TryGetProperty("modified_at", out var stamp) &&
                    stamp.ValueKind != System.Text.Json.JsonValueKind.Null)
                {
                    if (stamp.ValueKind != System.Text.Json.JsonValueKind.Number ||
                        !stamp.TryGetInt64(out var seconds))
                        throw new InvalidDataException("Invalid library entry");
                    modified = seconds;
                }
                entries.Add((new(uuid, name), modified));
            }
            return entries.AsReadOnly();
        }
        throw new IOException("Library changed repeatedly");
    }
}
