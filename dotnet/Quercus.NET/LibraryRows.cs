namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Rename by persistent ID, never by the visible row number.</summary>
    public static string RenameLibraryEntry(string path, LibraryEntry entry, string name, Action? verify = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0')) throw new ArgumentException("Invalid project name");
        var replacement = Utf8.GetBytes(name.Trim());
        return UpdateEntry(path, entry.Uuid, Expected(entry), (uri, length, key, size, expected, count) =>
        {
            fixed (byte* data = replacement)
                return Native.storage_library_rename_if_named(uri, length, key, size, expected, count,
                    data, (nuint)replacement.Length);
        }, verify);
    }

    /// <summary>Rename only the active writer's exact library row. The journal head stays unchanged.</summary>
    public static void RenameLeased(string path, LibraryRevision revision, Guid session, string expectedName,
        string name, Action? verify = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0') || session == Guid.Empty) throw new ArgumentException("Invalid project name or session");
        byte[] replacement = Utf8.GetBytes(name.Trim()), token = Utf8.GetBytes(session.ToString("N"));
        UpdateEntry(path, revision.Uuid, Utf8.GetBytes(expectedName), (uri, length, key, size, expected, count) =>
        {
            fixed (byte* data = replacement, writer = token)
                return Native.storage_library_rename_leased(uri, length, key, size, expected, count,
                    data, (nuint)replacement.Length, revision.Row, revision.Sequence, writer, (nuint)token.Length);
        }, verify);
    }

    /// <summary>The caller must obtain confirmation and back up the library first.</summary>
    public static string DeleteLibraryEntry(string path, LibraryEntry entry, Action? verify = null) =>
        UpdateEntry(path, entry.Uuid, Expected(entry), Native.storage_library_delete_if_named, verify);

    /// <summary>Delete exactly the confirmed and backed-up version, even
    /// when another workstation edits or replaces the project during backup.</summary>
    public static string DeleteLibraryVersion(string path, LibraryRevision revision, string expectedName) =>
        UpdateEntry(path, revision.Uuid, Utf8.GetBytes(expectedName), (uri, length, key, size, expected, count) =>
            Native.storage_library_delete_at(uri, length, key, size, expected, count, revision.Row, revision.Sequence), null);

    /// <summary>Encode expected row state for the checked library update.</summary>
    private static byte[] Expected(LibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry.Name);
        return Utf8.GetBytes(entry.Name);
    }

    /// <summary>Export from the isolated library snapshot. Never let the native
    /// writer truncate an existing file, even when another writer wins a race.</summary>
    public static void ExportLibraryEntry(string copy, string uuid, string destination)
    {
        string path = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(path), ".ove", StringComparison.OrdinalIgnoreCase) ||
            path.Contains('?') || File.Exists(path)) throw new IOException("Choose a new .ove file");
        var dir = Directory.CreateTempSubdirectory("oak-row-");
        try
        {
            string staged = Path.Combine(dir.FullName, "project.ove");
            if (staged.Contains('?')) throw new IOException("Ambiguous staging path");
            UpdateEntry(copy, uuid, Utf8.GetBytes("file://" + staged), Native.storage_library_export, null);
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(staged, temp);
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        finally { dir.Delete(true); }
    }

    private delegate int RowCommand(byte* uri, nuint length, byte* uuid, nuint size, byte* value, nuint count);

    /// <summary>Apply a verified row operation to a project identified by UUID.</summary>
    private static string UpdateEntry(string path, string uuid, byte[] value, RowCommand command, Action? verify)
    {
        if (!Guid.TryParse(uuid, out _) || uuid.Contains('\0')) throw new ArgumentException("Invalid project identifier");
        byte[] uri = LibraryUri(path), id = Utf8.GetBytes(uuid);
        if (!IsLibraryRoot(path)) throw new InvalidDataException("Expected an existing Quercus library");
        verify?.Invoke();
        // Even an empty existing display name requires a non-null pointer.
        fixed (byte* root = uri, key = id, data = value.Length == 0 ? new byte[1] : value)
        {
            int result = command(root, (nuint)uri.Length, key, (nuint)id.Length, data, (nuint)value.Length);
            if (result != 0) throw new LibraryOperationException(result, $"Library operation failed ({result})");
        }
        return uuid;
    }
}
