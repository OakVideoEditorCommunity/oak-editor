namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Only explicit write commands use a live library. All three
    /// operations allocate a fresh project UUID in the storage backend.</summary>
    public static string CreateLibraryEntry(string path, string name, Action? verify = null) =>
        AddLibraryEntry(path, name, Native.storage_library_create, verify);

    /// <summary>Create a separate library entry from an existing project.</summary>
    public static string DuplicateLibraryEntry(string path, string uuid, Action? verify = null)
    {
        if (uuid.IndexOfAny(['?', '&', '#']) >= 0) throw new ArgumentException("Invalid project identifier");
        return AddLibraryEntry(path, uuid, Native.storage_library_duplicate, verify);
    }

    // Stage a detached copy so assigning its name never modifies the open
    // project, the active undo stack or the user's original save target.
    /// <summary>Copy a project into the destination library.</summary>
    public static string CopyToLibrary(string path, byte[] snapshot, string name, Action? verify = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0')) throw new ArgumentException("Invalid name");
        var directory = Directory.CreateTempSubdirectory("oak-library-export-");
        try
        {
            using var copy = RestoreOve(snapshot);
            byte[] text = Utf8.GetBytes(name.Trim());
            fixed (byte* key = "projectname"u8, data = text)
                if (Native.project_set_setting(copy.project, key, (nuint)"projectname"u8.Length, data, (nuint)text.Length) == 0)
                    throw new InvalidOperationException("Cannot set project name");
            string file = Path.Combine(directory.FullName, "project.ove");
            copy.Save(file);
            return ImportLibraryEntry(path, file, verify);
        }
        finally
        {
            try { directory.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(ex.Message); }
        }
    }

    /// <summary>Import a project file as a library entry.</summary>
    public static string ImportLibraryEntry(string path, string source, Action? verify = null)
    {
        source = Path.GetFullPath(source);
        if (source.Contains('?') || !string.Equals(Path.GetExtension(source), ".ove", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an OVE project", nameof(source));
        if (!File.Exists(source)) throw new FileNotFoundException("Missing OVE project", source);
        return AddLibraryEntry(path, "file://" + source, Native.storage_library_import, verify);
    }

    private delegate int AddRow(byte* uri, nuint length, byte* value, nuint size, byte* uuid, nuint capacity);

    /// <summary>Share verification and result decoding among entry creation operations.</summary>
    private static string AddLibraryEntry(string path, string value, AddRow add, Action? verify)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Contains('\0')) throw new ArgumentException("Invalid project value");
        byte[] uri = LibraryUri(path);
        if (!IsLibraryRoot(path)) throw new InvalidDataException("Expected an existing Quercus library");
        byte[] text = Utf8.GetBytes(value);
        // A retry on a short buffer would create a second row. The current
        // storage contract returns one textual UUID, never a size probe.
        byte* id = stackalloc byte[128];
        int count;
        verify?.Invoke();
        fixed (byte* root = uri, input = text)
            count = add(root, (nuint)uri.Length, input, (nuint)text.Length, id, 128);
        if (count <= 0 || count >= 128) throw new IOException($"Cannot add project to library ({count})");
        return Utf8.GetString(id, count);
    }
}
