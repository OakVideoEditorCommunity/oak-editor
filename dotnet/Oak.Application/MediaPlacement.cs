using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Place the marked source range in insert or overwrite mode, allowing an untrimmed still to
    /// extend past its default duration.</summary>
    public void EditSource(Sequence seq, Footage item, ulong? video, ulong? audio, long start, long length,
        long offset, bool insert)
    {
        // A still video without audio may extend past its default five-second length.
        bool extendStill = item.IsStill && video != null && audio == null && offset == 0;
        if (!Sources.Contains(item) || (video != null && item.Width <= 0) || (audio != null && !item.HasAudio) ||
            (!extendStill && checked(offset + length) > FrameTime.Count(item.Width > 0 ?
                FrameTime.SourceLength(item.Length, item.Rate) : item.Length, seq.FrameRate)))
            throw new InvalidOperationException("Invalid source selection");
        Change(() => session.EditSource(seq.Id, item.Id, video, audio, start, length, offset, insert));
    }

    // One import gesture is one undo entry and one autosave snapshot. Never
    // publish a partially imported batch if probing or track placement fails.
    /// <summary>Import files into the requested bin with optional placement in the same edit
    /// group.</summary>
    public Footage[] ImportFiles(string[] paths, ulong? folder, Sequence? sequence = null,
        ulong? destination = null, long start = 0) =>
        ImportFilesAsync(paths, folder, sequence, destination, start, null).GetAwaiter().GetResult();

    // The callback runs between probes on the session thread. Without one,
    // all awaits complete synchronously for non-UI callers.
    public async Task<Footage[]> ImportFilesAsync(string[] paths, ulong? folder, Sequence? sequence,
        ulong? destination, long start, Func<string, int, int, Task>? progress)
    {
        var files = paths.Select(Path.GetFullPath).Distinct().ToArray();
        if (files.Length == 0) return [];
        foreach (var path in files)
            if (!File.Exists(path)) throw new FileNotFoundException(Path.GetFileName(path));
        Footage[] imported = [];
        await MediaGroupAsync("Import media", async () =>
        {
            imported = await ImportCore(files, folder, progress);
            if (destination is ulong track)
            {
                var seq = sequence ?? throw new InvalidOperationException("Select a sequence");
                PlaceMediaCore(seq, track, start, imported.Select(item =>
                {
                    var duration = item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length;
                    return (item, 0L, FrameTime.Count(duration, seq.FrameRate));
                }).ToArray());
            }
        });
        return imported;
    }

    /// <summary>Move newly imported IDs into the destination folder and return their footage records in
    /// input order.</summary>
    private async Task<Footage[]> ImportCore(string[] files, ulong? folder, Func<string, int, int, Task>? progress)
    {
        var ids = new ulong[files.Length];
        for (int i = 0; i < files.Length; ++i)
        {
            if (progress != null) await progress(files[i], i, files.Length);
            ids[i] = session.Import(files[i]);
        }
        if (folder is ulong parent)
            foreach (var id in ids) session.MoveImported(id, parent);
        var sources = Sources.ToDictionary(s => s.Id);
        return ids.Select(id => sources[id]).ToArray();
    }

    /// <summary>Place the supplied source ranges consecutively from the drop position.</summary>
    public void PlaceMedia(Sequence seq, ulong destination, long start,
        IReadOnlyList<(Footage Item, long Offset, long Length)> items) =>
        MediaGroup("Place media", () => PlaceMediaCore(seq, destination, start, items));

    // A rejected batch has no visible edits. Advance the revision only after
    // successful commit so a failed drop cannot invalidate a pending edit.
    /// <summary>Group dependent media commands so a failed placement can roll back earlier edits.</summary>
    private void MediaGroup(string label, Action edits) =>
        MediaGroupAsync(label, () => { edits(); return Task.CompletedTask; }).GetAwaiter().GetResult();

    private async Task MediaGroupAsync(string label, Func<Task> edits, Func<bool>? changed = null)
    {
        EnsureChangeAllowed();
        session.BeginEditGroup(label);
        try { await edits(); }
        catch
        {
            try { session.FinishEditGroup(false); }
            catch { BeginChange(); throw; } // Native rollback was inconclusive.
            throw;
        }
        if (changed?.Invoke() == false) session.FinishEditGroup(false);
        else Change(() => session.FinishEditGroup(true));
    }

    /// <summary>Validate the complete placement plan before clearing any destination intervals.</summary>
    private void PlaceMediaCore(Sequence seq, ulong destination, long start,
        IReadOnlyList<(Footage Item, long Offset, long Length)> items)
    {
        if (start < 0 || items.Count == 0) throw new ArgumentOutOfRangeException(nameof(start));
        var tracks = Tracks(seq.Id);
        var target = tracks.Single(t => t.Id == destination);
        if (target.Media == TrackMedia.Subtitle || target.Locked)
            throw new InvalidOperationException("Choose an unlocked audio or video track");
        var sources = Sources.ToDictionary(s => s.Id);
        var edits = new List<Action>();
        var destinations = new List<(ulong, long, long)>();
        foreach (var (item, offset, length) in items)
        {
            if (!sources.TryGetValue(item.Id, out var live) || live != item || length <= 0 || offset < 0 ||
                checked(offset + length) > FrameTime.Count(item.Width > 0 ?
                    FrameTime.SourceLength(item.Length, item.Rate) : item.Length, seq.FrameRate))
                throw new InvalidOperationException("Invalid media range");
            long first = start, end = checked(start + length);
            // Prefer the corresponding lane index, falling back to the first lane of that media kind if
            // absent.
            nuint Lane(TrackMedia media)
            {
                var lane = tracks.FirstOrDefault(t => t.Media == media && t.Index == target.Index)
                    ?? tracks.FirstOrDefault(t => t.Media == media && t.Index == 0);
                if (lane == null || lane.Locked) throw new InvalidOperationException("Missing or locked track");
                destinations.Add((lane.Id, first, end));
                return (nuint)lane.Index;
            }
            var video = item.Width > 0 ? Lane(TrackMedia.Video) : 0;
            var audio = item.HasAudio ? Lane(TrackMedia.Audio) : 0;
            if (item.Width > 0 && item.HasAudio)
                edits.Add(() => session.PlaceLinked(item.Id, first, end, offset, video, audio));
            else if (item.HasAudio)
                edits.Add(() => session.PlaceAudio(item.Id, audio, first, end, offset));
            else if (item.Width > 0)
                edits.Add(() => session.PlaceVideo(item.Id, video, first, end, offset));
            else throw new InvalidOperationException("Unsupported media");
            start = end;
        }
        session.SelectSequence(seq.Id);
        // Every lane has now passed validation. Clear all destinations before inserting
        // the first linked pair so later clears cannot cut through newly placed material.
        session.ClearOverwrites(seq.Id, destinations);
        foreach (var edit in edits) edit();
    }
}
