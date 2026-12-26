using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Mirror dropped directories and loose files under the current bin in one undoable edit.</summary>
    public (int Imported, int Skipped) ImportTree(IEnumerable<string> paths, ulong? parent)
    {
        var roots = paths.Select(Path.GetFullPath).Distinct(PathComparer).ToArray();
        if (roots.Length == 0) return default;
        int imported = 0, skipped = 0;
        MediaGroup("Import folders", () =>
        {
            // A parent is created before its children. Avoid AddFolder here because
            // it starts its own edit group for a nested folder.
            var pending = new Stack<(string Path, ulong? Parent)>();
            foreach (var root in roots.Reverse()) pending.Push((root, parent));
            while (pending.TryPop(out var entry))
            {
                var attributes = File.GetAttributes(entry.Path);
                // Do not follow directory links out of the tree or back to an ancestor.
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    skipped++;
                    continue;
                }
                ulong id;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    var folder = new DirectoryInfo(entry.Path);
                    id = session.CreateFolder(folder.Name);
                    foreach (var child in Directory.EnumerateFileSystemEntries(entry.Path).OrderDescending(PathComparer))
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
                if (entry.Parent is ulong destination) session.MoveImported(id, destination);
            }
        });
        return (imported, skipped);
    }

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
