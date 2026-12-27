using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public void PrecisionAt(ulong sequence, ulong[] clips, bool roll, bool head, long frame) =>
        Change(() => session.PrecisionAt(sequence, clips, roll, head, frame));
    public void PrecisionEdit(ulong sequence, ulong clip, PrecisionTool tool, bool head, long delta) =>
        Change(() => session.PrecisionEdit(sequence, clip, tool, head, delta));
    public AudioRouting AudioRouting(ulong id) => session.AudioRouting(id);
    public void SetAudioRouting(ulong id, AudioRouting routing) => Change(() => session.SetAudioRouting(id, routing));
    // Bin entries are emitted parent first, including descendants hidden by
    // the current search. Overlapping roots must never queue a clip twice.
    public ulong[] ProxyTargets(IEnumerable<ulong> roots)
    {
        var ids = roots.ToHashSet();
        foreach (var entry in BinEntries)
            if (entry.Parent is ulong parent && ids.Contains(parent)) ids.Add(entry.Id);
        return Sources.Where(s => ids.Contains(s.Id) && s.Width > 0 && !s.IsStill).Select(s => s.Id).ToArray();
    }

    public void DeleteProxies(ulong[] ids, string cache) =>
        Change(() => session.DeleteProxies(ids, cache));

    public void UseProxies(bool enabled, IReadOnlySet<ulong>? targets = null)
    {
        var changed = Sources.Where(item => (targets == null || targets.Contains(item.Id)) &&
            Proxy(item.Id) is { State: ProxyState.Ready } status &&
            status.Enabled != enabled).ToArray();
        if (changed.Length == 0) return;
        Change(() =>
        {
            session.BeginEditGroup("Use proxy media");
            try { foreach (var item in changed) session.EnableProxy(item.Id, enabled); }
            catch { session.FinishEditGroup(false); throw; }
            session.FinishEditGroup(true);
        });
    }

    public void NewFolder(string name, ulong? parent = null) => Change(() => session.AddFolder(name, parent));
    public BinRemovalPlan BinRemoval(ulong[] ids) => session.BinRemoval(ids);
    public void RemoveFromBin(ulong[] ids, BinRemovalPlan plan) => Change(() => session.RemoveFromBin(ids, plan));
    public void EditBin(ulong[] ids, ulong? destination, bool remove = false) => Change(() => session.EditBin(ids, destination, remove));
    public EditorSession.BinCopy[] CopyBin(ulong[] ids)
    {
        var paths = Sources.ToDictionary(item => item.Id, item => item.Path);
        var included = new HashSet<ulong>();
        var roots = ids.ToHashSet();
        var snapshot = new List<EditorSession.BinCopy>();
        foreach (var item in BinEntries)
        {
            bool child = item.Parent is ulong parent && included.Contains(parent);
            if (!child && !roots.Contains(item.Id)) continue;
            if (!paths.TryGetValue(item.Id, out var path) && item.Folder == null)
                throw new NotSupportedException("Copy supports folders and footage only");
            snapshot.Add(new(item.Id, child ? item.Parent : null, item.Folder, path));
            included.Add(item.Id);
        }
        if (!roots.IsSubsetOf(included)) throw new ArgumentException("Missing bin entry");
        return snapshot.ToArray();
    }

    public void PasteBin(EditorSession.BinCopy[] snapshot, ulong? destination) => Change(() => session.PasteBin(snapshot, destination));
    public void PlaceSequence(ulong host, ulong source, ulong target, long start)
    {
        long frames = FrameTime.Count(Length(source), Sequences.Single(s => s.Id == host).FrameRate);
        Change(() => session.PlaceSequence(host, source, target, start, frames));
    }
    public void CopyTimeline(ulong sequence, ulong[] ids) => session.CopyTimeline(sequence, ids, followLinks: false);
    public void PasteWithCaptions(ulong sequence, long frame, bool insert, Captions before, Captions after, ulong? targetTrack = null) =>
        Change(() =>
        {
            session.BeginEditGroup("Paste clips and captions");
            try
            {
                session.ReplaceCaptions(sequence, before, after);
                session.PasteTimeline(sequence, frame, insert, targetTrack);
            }
            catch { session.FinishEditGroup(false); throw; }
            session.FinishEditGroup(true);
        });

    public void PasteTimeline(ulong sequence, long frame, bool insert, ulong? targetTrack = null) =>
        Change(() => session.PasteTimeline(sequence, frame, insert, targetTrack));
    public void ClipCommand(ulong sequence, ulong[] ids, EditOperation op, string name = "", double speed = 1) =>
        ClipCommand(sequence, ids, op, name, speed, 0.5m);

    public void ClipCommand(ulong sequence, ulong[] ids, EditOperation op, string name, double speed, decimal transitionSeconds) =>
        Change(() => session.ClipCommand(sequence, ids, op, name, speed, transitionSeconds));
    public void RemoveTrack(ulong sequence, ulong id) => Change(() => session.RemoveTrack(sequence, id));
    public void RemoveEmptyTrack(ulong sequence, ulong id) => Change(() => session.RemoveEmptyTrack(sequence, id));
    public void DeleteTargetRange(ulong sequence, long start, long end, bool ripple, IReadOnlySet<ulong> targets)
    {
        var tracks = session.Tracks(sequence).Where(t => !t.Locked).ToArray();
        var lanes = tracks.Where(t => t.Media != TrackMedia.Subtitle).ToArray();
        var excluded = lanes.Where(t => !targets.Contains(t.Id)).ToArray();
        var indices = tracks.Where(t => t.Media == TrackMedia.Subtitle && targets.Contains(t.Id))
            .Select(t => t.Index).ToHashSet();
        var before = session.ReadCaptions(sequence);
        var after = before.DeleteRange(indices, start, end, ripple);
        bool media = excluded.Length < lanes.Length;
        if (!media && ReferenceEquals(before, after)) return;
        Change(() =>
        {
            session.BeginEditGroup(ripple ? "Extract targeted range" : "Lift targeted range");
            try
            {
                if (!ReferenceEquals(before, after)) session.ReplaceCaptions(sequence, before, after);
                if (media)
                {
                    // The native range command filters by track lock. Scope the
                    // extra locks to this transaction so rollback, undo and redo
                    // all leave the user's lock settings unchanged.
                    foreach (var track in excluded) session.SetTrack(track.Id, TrackSwitch.Locked, true);
                    session.DeleteRange(sequence, start, end, ripple);
                    foreach (var track in excluded) session.SetTrack(track.Id, TrackSwitch.Locked, false);
                }
            }
            catch { session.FinishEditGroup(false); throw; }
            session.FinishEditGroup(true);
        });
    }

    public void DeleteRange(ulong sequence, long start, long end, bool ripple) =>
        Change(() => session.DeleteRange(sequence, start, end, ripple));
    public IReadOnlyList<(Rational Time, string Label)> Markers(ulong sequence) => session.Markers(sequence);
    public void Marker(ulong sequence, Rational time, string? name) => Change(() => session.Marker(sequence, time, name));
    public (Rational Start, Rational End)? WorkArea(ulong sequence) => session.WorkArea(sequence);
    public void WorkArea(ulong sequence, Rational start, Rational end, bool enabled) =>
        Change(() => session.WorkArea(sequence, start, end, enabled));
}
