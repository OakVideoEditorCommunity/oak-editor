namespace Quercus;

public sealed unsafe partial class EditorSession
{
    // Snapshot only folder names and source paths. Pasting allocates fresh graph
    // IDs, even when the original item is still present in the destination.
    public sealed record BinCopy(ulong Id, ulong? Parent, string? Folder, string? Path);

    public void PasteBin(IReadOnlyList<BinCopy> snapshot, ulong? destination, string? compositions = null)
    {
        if (snapshot.Count == 0) return;
        var copies = new Dictionary<ulong, ulong>();
        BeginEditGroup("Paste project items");
        try
        {
            foreach (var item in snapshot)
            {
                var parent = item.Parent is ulong id ? copies[id] : destination;
                var copy = item.Folder != null ? CreateFolder(item.Folder) : Import(item.Path!);
                if (parent is ulong folder) MoveImported(copy, folder);
                copies.Add(item.Id, copy);
            }
            if (compositions != null) SetEffectsSnapshot(compositions);
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }

    // Bin commands only change project nodes. Never delete a file, proxy or library row.
    /// <summary>Apply a project-bin move or removal to the specified entries.</summary>
    public void EditBin(ulong[] ids, ulong? destination, bool remove, string? compositions = null)
    {
        var entries = BinEntries().ToDictionary(item => item.Id);
        if (ids.Any(id => !entries.ContainsKey(id))) throw new ArgumentException("Missing bin entry");
        var targets = ids.Distinct().Where(id => remove || entries[id].Parent != destination).ToArray();
        if (targets.Length == 0 && compositions == null) return;
        ulong folder = destination ?? Native.project_root(project);
        BeginEditGroup(remove ? "Remove from project" : "Move to folder");
        try
        {
            foreach (ulong id in targets)
                RunEdit(remove ? EditOperation.DeleteEntry : EditOperation.MoveEntry, new() { a = id, b = folder }, "");
            if (compositions != null) SetEffectsSnapshot(compositions);
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }

    /// <summary>Assign an imported item to its destination folder.</summary>
    public void MoveImported(ulong id, ulong parent) =>
        RunEdit(EditOperation.MoveEntry, new() { a = id, b = parent }, "");

    /// <summary>Create a bin folder under the supplied parent.</summary>
    public ulong AddFolder(string name, ulong? parent)
    {
        if (parent == null) return CreateFolder(name);
        BeginEditGroup("New folder");
        ulong id;
        try
        {
            id = CreateFolder(name);
            RunEdit(EditOperation.MoveEntry, new() { a = id, b = parent.Value }, "");
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
        return id;
    }

    /// <summary>Place a nested sequence as media on a host track.</summary>
    public void PlaceSequence(ulong host, ulong source, ulong target, long start, long frames)
    {
        if (host == source || frames <= 0 || start < 0) throw new ArgumentException("Invalid nested sequence");
        ActivateSequence(host);
        var track = Tracks(host).Single(t => t.Id == target && t.Media == TrackMedia.Video && !t.Locked);
        long end = checked(start + frames);
        BeginEditGroup("Place sequence");
        try
        {
            ClearOverwrites(host, [(target, start, end)]);
            var placed = RunEdit(EditOperation.PlaceNestedSequenceClip, new()
                { a = source, track_index = (nuint)track.Index, in_ts = start, out_ts = end }, "");
            AttachCameraAudio(host, placed.primary, true);
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }
}
