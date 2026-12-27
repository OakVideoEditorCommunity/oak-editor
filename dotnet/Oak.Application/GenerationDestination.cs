using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed class GenerationDestination
{
    public const string FileName = "generation-destinations.json";
    private const int MaximumBytes = 1048576;
    private static readonly object StoreLock = new();
    private static readonly Dictionary<string, SemaphoreSlim> SelectionLocks = new(StringComparer.Ordinal);
    private readonly string file;
    private readonly string project;
    private readonly string fallback;
    private readonly SemaphoreSlim selection;

    /// <summary>Scope generated media preferences to a project and retain its unattended
    /// fallback.</summary>
    public GenerationDestination(OakPaths paths, string project, string fallback)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(project) || project.Length > 4096 || project.Contains('\0'))
            throw new ArgumentException("Invalid generation project", nameof(project));
        if (string.IsNullOrWhiteSpace(paths.Config) || paths.Config.Contains('\0'))
            throw new ArgumentException("Invalid Oak configuration directory", nameof(paths));
        file = Path.GetFullPath(Path.Combine(paths.Config, FileName));
        // A library identifier may include connection details. Keep it out of preferences.
        this.project = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(project)));
        this.fallback = Normalize(fallback, nameof(fallback));
        string key = file + "\0" + this.project;
        lock (StoreLock)
        {
            if (!SelectionLocks.TryGetValue(key, out selection!))
                SelectionLocks.Add(key, selection = new SemaphoreSlim(1, 1));
        }
    }

    /// <summary>Find an explicit output directory for this project, if configured.</summary>
    public string? Get()
    {
        lock (StoreLock)
        {
            if (!Read(file).TryGetValue(project, out string? directory)) return null;
            try { return Normalize(directory, nameof(directory)); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
        }
    }

    /// <summary>Update one project under the shared store lock.</summary>
    public void Set(string directory)
    {
        directory = Normalize(directory, nameof(directory));
        lock (StoreLock)
        {
            var destinations = Read(file);
            destinations[project] = directory;
            Write(file, destinations);
        }
    }

    /// <summary>Prefer a saved choice, otherwise honor picker cancellation or use the unattended
    /// fallback.</summary>
    public async Task<string?> ResolveAsync(bool prompt,
        Func<CancellationToken, Task<string?>> select, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(select);
        cancel.ThrowIfCancellationRequested();
        if (Get() is { } existing) return existing;
        if (!prompt) return fallback;
        await selection.WaitAsync(cancel);
        try
        {
            if (Get() is { } selected) return selected;
            string? directory = await select(cancel);
            cancel.ThrowIfCancellationRequested();
            if (directory == null) return null;
            directory = Normalize(directory, nameof(select));
            Set(directory);
            return directory;
        }
        finally { selection.Release(); }
    }

    /// <summary>Resolve an explicit destination to an absolute directory.</summary>
    private static string Normalize(string directory, string parameter)
    {
        if (string.IsNullOrWhiteSpace(directory) || directory.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(directory)) throw new ArgumentException("Invalid generation directory", parameter);
        return Path.GetFullPath(directory);
    }

    /// <summary>Read destination settings without requiring prior configuration.</summary>
    private static Dictionary<string, string> Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > MaximumBytes || JsonNode.Parse(stream) is not JsonObject json ||
                ((int?)json["version"] ?? 1) != 1 || json["projects"] is not JsonObject projects)
                return [];
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (project, node) in projects)
                if (node is JsonValue value && value.TryGetValue(out string? directory) && directory != null)
                    result[project] = directory;
            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or FormatException or OverflowException or NullReferenceException)
        { return []; }
    }

    /// <summary>Persist the full map so other projects retain their choices.</summary>
    private static void Write(string file, Dictionary<string, string> destinations)
    {
        var projects = new JsonObject();
        foreach (var (project, folder) in destinations.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            projects[project] = folder;
        string json = new JsonObject { ["version"] = 1, ["projects"] = projects }.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > MaximumBytes) throw new InvalidDataException("Generation destinations too large");
        string directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".{Path.GetFileName(file)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally { File.Delete(temporary); }
    }
}
