using System.Text;

namespace OakEffects;

public sealed partial class EffectsView
{
    // Treat embedded paths only as hints. Match collected footage below the
    // chosen project, never an absolute path or a link out of that directory.
    internal static string? CollectedMedia(string project, string hint)
    {
        var parts = hint.Replace('\\', '/').Split('/');
        int start = Array.FindLastIndex(parts, p => p.Equals("(Footage)", StringComparison.OrdinalIgnoreCase));
        if (start < 0) start = parts.Length - 1;
        if (parts.Length - start > 32 || Path.GetExtension(parts[^1]).ToLowerInvariant() is not
            (".wav" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".exr" or ".tiff" or ".tif" or ".bmp"
            or ".mp4" or ".mov" or ".mxf" or ".mkv" or ".avi" or ".webm" or ".m4v")) return null;
        var location = Path.GetDirectoryName(Path.GetFullPath(project))!;
        if (Path.GetFileName(location).Equals("(Footage)",StringComparison.OrdinalIgnoreCase)
            && parts[start].Equals("(Footage)",StringComparison.OrdinalIgnoreCase)) start++;
        foreach (string part in parts[start..])
        {
            if (part is "" or "." or ".." || part.Contains(':') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            location = Path.Combine(location,part);
            if ((!File.Exists(location) && !Directory.Exists(location)) ||
                File.GetAttributes(location).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        return File.Exists(location) ? location : null;
    }

    internal Func<ulong?>? ImportFolder;

    internal void ImportAepProject(string path, byte[] bytes)
    {
        using var source = new Editor();
        source.Open(bytes, Path.GetFileNameWithoutExtension(path), true);
        var project = Editor.ReadProject(Encoding.UTF8.GetBytes(source.SerializeProject()));
        var prefix = Guid.NewGuid().ToString("N") + "/";
        var resolved = new Dictionary<string,string>();
        var missing = new List<string>();
        foreach (var (key,hint) in project.Media)
        {
            try
            {
                if (CollectedMedia(path,hint) is { } file)
                {
                    resolved[prefix + key] = file;
                    continue;
                }
                missing.Add(key + " · " + hint);
            }
            catch (Exception ex) { missing.Add(key + " · " + ex.Message); }
        }
        var info = L.Format("Linked {0} of {1} media references",resolved.Count,project.Media.Count);
        var report = string.Join("\n", new[] { info }.Concat(missing).Append(project.Report));
        using var staging = new Editor();
        staging.ImportScenes(project with { Report = report }, prefix, replaceDraft: true);
        host.ImportCompositionBundle(Path.GetFileNameWithoutExtension(path), staging.SerializeProject(), resolved, ImportFolder?.Invoke());
        Synchronize();
        HostChanged();
        vm.Status = info;
    }
}
