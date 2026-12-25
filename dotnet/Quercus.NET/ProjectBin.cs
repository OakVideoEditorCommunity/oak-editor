namespace Quercus;

public sealed unsafe partial class EditorSession
{
    // Bin commands only change project nodes. Never delete a file, proxy or library row.
    public void EditBin(ulong[] ids, ulong? destination, bool remove)
    {
        var entries = BinEntries().ToDictionary(item => item.Id);
        if (ids.Any(id => !entries.ContainsKey(id))) throw new ArgumentException("Missing bin entry");
        var targets = ids.Distinct().Where(id => remove || entries[id].Parent != destination).ToArray();
        if (targets.Length == 0) return;
        ulong folder = destination ?? Native.project_root(project);
        BeginEditGroup(remove ? "Remove from project" : "Move to folder");
        try
        {
            foreach (ulong id in targets)
                RunEdit(remove ? EditOperation.DeleteEntry : EditOperation.MoveEntry, new() { a = id, b = folder }, "");
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }

    public void MoveImported(ulong id, ulong parent) =>
        RunEdit(EditOperation.MoveEntry, new() { a = id, b = parent }, "");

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
