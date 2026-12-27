using Quercus;

namespace Oak.Application;

public static class SubtitleFiles
{
    /// <summary>Map a subtitle suffix to its interchange format.</summary>
    public static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".srt" => "srt",
        ".ass" => "ass",
        ".vtt" => "vtt",
        _ => throw new ArgumentException("SRT / WebVTT (.vtt) / ASS")
    };

    /// <summary>Check length before opening so pipes cannot stall import.</summary>
    public static byte[] Read(string path)
    {
        // FIFOs and empty files report zero length. Avoid waiting for a writer.
        if (new FileInfo(path).Length == 0) throw new InvalidDataException("Expected a non-empty subtitle file");
        using var file = File.OpenRead(path);
        if (file.Length > 16 * 1024 * 1024) throw new InvalidDataException("16 MiB maximum");
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        if (file.ReadByte() >= 0) throw new IOException("Subtitle file changed");
        return data;
    }

    /// <summary>Stage encoded subtitles before committing a new file or approved replacement.</summary>
    public static void WriteNew(string path, string text, CancellationToken cancellation = default,
        ExportReplacement? replacement = null)
    {
        cancellation.ThrowIfCancellationRequested();
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            using (var writer = new StreamWriter(output))
                writer.Write(text);
            ExportReplacement.Publish(temp, path, replacement, cancellation);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
