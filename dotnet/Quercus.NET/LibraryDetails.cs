using System.Text.Json;

namespace Quercus;

public readonly record struct LibraryDetails(long ModifiedSeconds, long DurationMilliseconds,
    int Tracks, int Clips, int Footage);

public sealed unsafe partial class EditorSession
{
    /// <summary>Create an empty Quercus library without replacing an existing
    /// database or attaching orphaned recovery files to the new database.</summary>
    public static void CreateEmptyLibrary(string path)
    {
        string target = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(target) ?? throw new ArgumentException(nameof(path));
        string temporary = Path.Combine(directory, $".oak-{Guid.NewGuid():N}.db");
        var uri = LibraryUri(temporary);
        // Verify the destination before writing a project copy.
        void CheckDestination()
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                try { File.GetAttributes(target + suffix); }
                catch (FileNotFoundException) { continue; }
                throw new IOException($"Library or recovery file already exists: {target + suffix}");
            }
        }
        Directory.CreateDirectory(directory);
        CheckDestination();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (new FileStream(temporary, options)) { }
        try
        {
            // Listing initializes the schema. Closing the last connection
            // checkpoints SQLite before we publish the single database file.
            int length;
            try
            {
                fixed (byte* root = uri)
                    length = Native.storage_library_list_json(root, (nuint)uri.Length, null, 0);
                if (length != 2 || !IsLibrary(temporary)) throw new IOException("Cannot initialize an empty project library");
            }
            finally { CloseLibraryCopy(temporary); }
            if (File.Exists(temporary + "-wal") && new FileInfo(temporary + "-wal").Length > 0)
                throw new IOException("Cannot initialize an empty project library");
            CheckDestination();
            File.Move(temporary, target, overwrite: false);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" }) File.Delete(temporary + suffix);
        }
    }

    /// <summary>Read one row from a private library snapshot. A failed graph
    /// replay must not look like a legitimate empty project.</summary>
    public static LibraryDetails ReadLibraryDetails(string path, string uuid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        var uri = LibraryUri(path);
        if (!IsLibraryRoot(path)) throw new InvalidDataException("Expected a Quercus library copy");
        var id = Utf8.GetBytes(uuid);
        // Fixed numeric fields fit in one call. Avoid replaying just to query size.
        var data = new byte[512];
        int length;
        fixed (byte* root = uri, row = id, output = data)
            length = Native.storage_library_details_json(root, (nuint)uri.Length, row, (nuint)id.Length,
                output, (nuint)data.Length);
        // A non-positive length is a QUERCUSSTORAGE_E_* code; an oversized
        // length only means the fixed buffer was too small.
        if (length <= 0) throw new LibraryOperationException(length, $"Cannot read project details ({length})");
        if (length >= data.Length) throw new IOException($"Cannot read project details ({length})");
        using var json = JsonDocument.Parse(data.AsMemory(0, length));
        var fields = json.RootElement;
        return new(fields.GetProperty("modified_at").GetInt64(), fields.GetProperty("duration_ms").GetInt64(),
            fields.GetProperty("track_count").GetInt32(), fields.GetProperty("clip_count").GetInt32(),
            fields.GetProperty("footage_count").GetInt32());
    }
}
