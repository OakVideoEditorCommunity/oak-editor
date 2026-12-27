using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Mirror dropped directories and loose files under the current bin in one undoable edit.</summary>
    public (int Imported, int Skipped) ImportTree(IEnumerable<string> paths, ulong? parent) =>
        ImportTreeAsync(paths, parent, null).GetAwaiter().GetResult();

    public async Task<(int Imported, int Skipped)> ImportTreeAsync(IEnumerable<string> paths, ulong? parent,
        Func<string, int, int, Task>? progress)
    {
        var roots = paths.Select(Path.GetFullPath).Select(Path.TrimEndingDirectorySeparator).Distinct(PathComparer).ToArray();
        if (roots.Length == 0) return default;
        int imported = 0, skipped = 0;
        bool changed = false;
        await MediaGroupAsync("Import folders", async () =>
        {
            // A parent is created before its children. Avoid AddFolder here because
            // it starts its own edit group for a nested folder.
            var pending = new Stack<(string Path, ulong? Parent)>();
            foreach (var root in roots.Reverse()) pending.Push((root, parent));
            while (pending.TryPop(out var entry))
            {
                if (progress != null) await progress(entry.Path, imported + skipped, 0);
                string[]? children = null;
                try
                {
                    var attributes = File.GetAttributes(entry.Path);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        // Cloud placeholders can have ReparsePoint without being links.
                        // Only directory links can escape the tree or form cycles.
                        if ((attributes & FileAttributes.ReparsePoint) != 0 &&
                            new DirectoryInfo(entry.Path).LinkTarget != null)
                        {
                            skipped++;
                            continue;
                        }
                        children = Directory.GetFileSystemEntries(entry.Path);
                        Array.Sort(children, PathComparer);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    skipped++;
                    continue;
                }
                ulong id;
                if (children != null)
                {
                    id = session.CreateFolder(new DirectoryInfo(entry.Path).Name);
                    foreach (var child in children.Reverse())
                        pending.Push((child, id));
                }
                else
                {
                    // Quercus probes before attaching a node. A sidecar or corrupt
                    // file can be skipped, but other edit failures must roll back.
                    try { id = session.Import(entry.Path); }
                    catch (EditException error) when (error.Message.Contains("failed to probe", StringComparison.Ordinal))
                    {
                        skipped++;
                        continue;
                    }
                    imported++;
                }
                changed = true;
                if (entry.Parent is ulong destination) session.MoveImported(id, destination);
            }
        }, () => changed);
        return (imported, skipped);
    }

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
