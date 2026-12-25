using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

/// <summary>Remember only successful local OVE opens and saves. Keep names
/// intact even when paths contain line breaks or non-ASCII characters.</summary>
public sealed class RecentProjects(string directory)
{
    private readonly string file = Path.Combine(directory, "recent-projects.json");
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public IReadOnlyList<string> Read()
    {
        try
        {
            if (new FileInfo(file).Length > 1048576 || JsonNode.Parse(File.ReadAllText(file)) is not JsonArray data)
                return [];
            return data.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : "")
                .Where(Valid).Distinct(Paths).Take(12).ToArray();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        { return []; }
    }

    private static bool Valid(string path) => !path.Contains('\0') && Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetExtension(path), ".ove", StringComparison.OrdinalIgnoreCase);

    public void Clear() { if (File.Exists(file)) File.Delete(file); }

    public void Remember(string path)
    {
        if (!Valid(path)) return;
        var entries = new JsonArray();
        foreach (var name in Read().Prepend(Path.GetFullPath(path)).Distinct(Paths).Take(12)) entries.Add((JsonNode?)JsonValue.Create(name));
        Directory.CreateDirectory(directory);
        string temporary = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, entries.ToJsonString());
            File.Move(temporary, file, true);
        }
        finally { File.Delete(temporary); }
    }
}
