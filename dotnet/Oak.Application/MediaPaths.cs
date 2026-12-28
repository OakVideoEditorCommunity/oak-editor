using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oak.Application;

public sealed record MediaPathMapping(string Source, string Target)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Source) || string.IsNullOrWhiteSpace(Target) ||
            Source.Contains('\0') || Target.Contains('\0') ||
            !Path.IsPathFullyQualified(Source) || !Path.IsPathFullyQualified(Target))
            throw new ArgumentException("Path mappings require absolute source and target paths");
    }
}

public enum MediaRelocationMode
{
    PathMapping,
    LibraryCommit,
    SaveCopy,
    WorkingCopyOnly
}

public static class MediaPaths
{
    private static string MappingFile => Environment.GetEnvironmentVariable("OAK_PATH_MAPPINGS") ??
        Path.Combine(OakPaths.Current.Config, "path-mappings.json");

    private static StringComparison Comparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static IReadOnlyList<MediaPathMapping> Load()
    {
        if (!File.Exists(MappingFile)) return [];
        var mappings = JsonSerializer.Deserialize(File.ReadAllText(MappingFile), MediaPathJson.Default.MediaPathMappingArray)
            ?? throw new InvalidDataException("Invalid path mappings");
        foreach (var mapping in mappings) mapping.Validate();
        return mappings;
    }

    public static void Save(IEnumerable<MediaPathMapping> mappings)
    {
        var unique = new Dictionary<string, string>(StringComparer.FromComparison(Comparison));
        foreach (var mapping in mappings)
        {
            mapping.Validate();
            unique[mapping.Source] = mapping.Target;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(MappingFile)!);
        string temporary = MappingFile + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonSerializer.Serialize(unique.Select(pair =>
            new MediaPathMapping(pair.Key, pair.Value)).ToArray(), MediaPathJson.Default.MediaPathMappingArray));
        File.Move(temporary, MappingFile, true);
    }

    public static void Add(MediaPathMapping mapping) =>
        Save(Load().Where(existing => !existing.Source.Equals(mapping.Source, Comparison)).Append(mapping));

    public static string Resolve(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        return Load().OrderByDescending(mapping => mapping.Source.Length)
            .Select(mapping => Remap(path, mapping.Source, mapping.Target))
            .FirstOrDefault(mapped => mapped != null) ?? path;
    }

    public static string Remap(string path, string source, string target)
    {
        if (string.IsNullOrEmpty(path)) return path;
        string prefix = Path.TrimEndingDirectorySeparator(source);
        if (path.Equals(prefix, Comparison)) return target;
        string directory = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(directory, Comparison)) return null!;
        return Path.Combine(target, path[directory.Length..]);
    }

    public static MediaRelocationMode RelocationMode(bool hasWriterLease, bool remoteLibrary, string? savedPath) =>
        hasWriterLease
            ? (remoteLibrary ? MediaRelocationMode.PathMapping : MediaRelocationMode.LibraryCommit)
            : (!string.IsNullOrWhiteSpace(savedPath) ? MediaRelocationMode.SaveCopy : MediaRelocationMode.WorkingCopyOnly);

    public static string CommonRoot(IEnumerable<string> paths)
    {
        string? root = null;
        foreach (string path in paths)
        {
            string? parent = Path.GetDirectoryName(path);
            if (parent == null) return "";
            root = parent;
            break;
        }
        if (root == null) return "";
        while (true)
        {
            if (paths.All(path => Remap(path, root, "x") != null) || root == Path.GetPathRoot(root))
                return root;
            root = Path.GetDirectoryName(root);
            if (root == null) return "";
        }
    }
}

[JsonSerializable(typeof(MediaPathMapping[]))]
public partial class MediaPathJson : JsonSerializerContext;
