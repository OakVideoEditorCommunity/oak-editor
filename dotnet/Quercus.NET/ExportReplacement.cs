namespace Quercus;

/// <summary>Identity of the export target shown in the overwrite prompt. Hold the
/// original metadata across queue delays and encoding, never a global switch.</summary>
public sealed class ExportReplacement
{
    private readonly string path;
    private readonly (long Bytes, DateTime Created, DateTime Modified) stamp;

    /// <summary>Record the destination identity at the time overwrite is approved.</summary>
    public ExportReplacement(string destination)
    {
        path = Path.GetFullPath(destination);
        stamp = Stamp(path);
    }

    /// <summary>Capture file length and timestamps for a later replacement check.</summary>
    private static (long, DateTime, DateTime) Stamp(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
            throw new IOException("Cannot replace a missing, linked or read-only export target.");
        return (file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc);
    }

    /// <summary>Refuse replacement if the selected file no longer matches the approved target.</summary>
    internal static void Validate(string path, ExportReplacement? replacement)
    {
        if (replacement == null)
        {
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Output already exists");
        }
        else if (path != replacement.path || Stamp(path) != replacement.stamp)
            throw new IOException("Export destination changed. Confirm the new file before replacing it.");
    }

    /// <summary>Publish only a complete staged file on the destination filesystem.
    /// Without approval the rename must fail if a file appeared during rendering.</summary>
    public static void Publish(string staged, string destination, ExportReplacement? replacement, CancellationToken cancel)
    {
        string full = Path.GetFullPath(destination);
        Validate(full, replacement);
        cancel.ThrowIfCancellationRequested();
        File.Move(staged, full, overwrite: replacement != null);
    }
}
