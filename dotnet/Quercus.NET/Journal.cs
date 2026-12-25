namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Load only a complete journal revision from the expected library row.
    /// Use an isolated reader so a cached database connection never survives a file switch.</summary>
    public static EditorSession OpenRevision(string path, LibraryRevision head, long sequence)
    {
        if (sequence < 1 || sequence > head.Sequence || head.Row <= 0 || !IsLibraryRoot(path))
            throw new ArgumentOutOfRangeException(nameof(sequence));
        var uri = LibraryUri(path);
        var key = Utf8.GetBytes(head.Uuid);
        fixed (byte* root = uri, id = key)
        {
            var project = Native.storage_library_open_at(root, (nuint)uri.Length, id, (nuint)key.Length,
                head.Row, head.Sequence, sequence);
            if (project == 0) throw new InvalidDataException("Revision unavailable or library changed");
            return new(Native.editor_from_project_handle(project), 0);
        }
    }
}
