using Quercus;

namespace Oak.Application;

/// <summary>One active document per process until Quercus has per-project history.
/// Takes ownership of the supplied session, including on initialization failure.</summary>
public sealed partial class ProjectDocument : IDisposable
{
    private EditorSession session;
    private RecoveryJournal journal;
    private readonly string recoveryDirectory;
    private bool dirty, disposed;
    private static int active;

    private string? libraryName;
    public void AcknowledgeLibraryName(string name) => libraryName = name;
    public void RenameCopy(string name) => Change(() =>
    {
        session.SetProjectName(name);
        libraryName = null;
    });

    public ProjectDocument(EditorSession session, string recovery, string? libraryName = null)
    {
        if (Interlocked.Exchange(ref active, 1) != 0)
        {
            session.Dispose();
            throw new InvalidOperationException("Close the current project first");
        }
        try
        {
            EditHistory.Clear();
            recoveryDirectory = recovery;
            this.session = session;
            this.libraryName = libraryName;
            journal = new(session, recovery, TimeSpan.FromSeconds(20));
        }
        catch
        {
            Interlocked.Exchange(ref active, 0);
            session.Dispose();
            throw;
        }
    }

    // Owner-thread only. Track raw SDK workers, never dispatcher continuations.
    // A new seek can replace a pending frame before its worker has stopped.
    private readonly List<Task> workers = [];
    private Task<T> Track<T>(Task<T> work)
    {
        workers.RemoveAll(static t => t.IsCompleted);
        workers.Add(work);
        return work;
    }

    private Task? export, exchange;

    public Task ExportTimelineAsync(string path, CancellationToken cancel, ExportReplacement? replacement = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (export is { IsCompleted: false }) throw new InvalidOperationException("Export already running");
        var work = session.ExportTimelineAsync(path, cancel, replacement);
        workers.RemoveAll(static t => t.IsCompleted);
        workers.Add(work);
        return exchange = export = work;
    }

    public Task ExportAsync(ulong id, string path, ExportPreset preset, IProgress<double> progress, CancellationToken cancel,
        bool burnCaptions = true, VideoQuality? quality = null, ExportSettings? settings = null, Task? start = null,
        ExportReplacement? replacement = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (exchange is { IsCompleted: false }) throw new InvalidOperationException("Export already running");
        var work = session.ExportAsync(id, path, preset, burnCaptions, progress, cancel, quality, settings, start, replacement);
        // Cancellation may complete out of order. Keep all snapshots in the disposal fence.
        if (export != null) workers.Remove(export);
        workers.RemoveAll(static t => t.IsCompleted);
        export = export is { IsCompleted: false } ? Task.WhenAll(export, work) : work;
        workers.Add(export);
        return work;
    }

    public bool PreviewPending => workers.Any(t => t != generating && t != export && !t.IsCompleted);
    public Guid Id => journal.Id;
    public string ProjectName => string.IsNullOrWhiteSpace(libraryName) ? session.ProjectName : libraryName;
    public string? RetainedBackup => journal.RetainedBackup;
    public bool Dirty => dirty;
    public string? SavedPath => journal.SavedPath;
    public IReadOnlyList<Sequence> Sequences => session.VideoSequences();
    public IReadOnlyList<string> Media => session.FootagePaths();
    public IReadOnlyList<EditorSession.BinEntry> BinEntries => session.BinEntries();
    public IReadOnlyList<Footage> Sources => session.MediaItems();
    public void RelocatePathPrefix(string source, string target)
    {
        EnsureChangeAllowed();
        session.RelocatePathPrefix(source, target);
        RecordChange();
    }
    public (int Width, int Height)? StillExtent(ulong clip) => session.StillExtent(clip);
    public IReadOnlyList<TimelineTrack> Tracks(ulong sequence) => session.Tracks(sequence);
    public Rational Length(ulong sequence) => session.SequenceLength(sequence);
    public Task<DisplayFrame> RenderSharedAsync(ulong id, Rational time, int width, int height, CancellationToken cancel) =>
        Track(session.RenderSharedAsync(id, time, width, height, cancel));

    public Task<DisplayFrame> RenderPlaybackAsync(ulong id, Rational time, int width, int height,
        long frame, long distance, ulong generation, bool share, CancellationToken cancel, float[]? destination = null, int[]? bgra = null) =>
        Track(session.RenderPlaybackAsync(id, time, width, height, frame, distance, generation, share, cancel, destination, bgra));

    public Task<DisplayFrame> RenderIntoAsync(ulong id, Rational time, int width, int height, float[] buffer, CancellationToken cancel) =>
        Track(session.RenderIntoAsync(id, time, width, height, buffer, cancel));

    public Task<DisplayFrame> RenderAsync(ulong id, Rational time, int width, int height, CancellationToken cancel) =>
        Track(session.RenderAsync(id, time, width, height, cancel));

    public Task<DisplayFrame> ThumbnailAsync(VideoSource source, int width, int height, CancellationToken cancel) =>
        Track(session.ThumbnailAsync(source.Footage, source.MediaIn, width, height, cancel));

    public Task<float[]> MixAsync(ulong id, long start, int frames, CancellationToken cancel) =>
        Track(session.MixAsync(id, start, frames, cancel));

    public void PlaceRecording(ulong sequence, ulong track, long start, Recording take) =>
        Change(() => session.PlaceRecording(sequence, track, start, take));

    public void PlaceTestTone(ulong sequence, long start, string path, ExportReplacement? replacement = null) =>
        Change(() => session.PlaceTestTone(sequence, start, path, replacement));

    public void PlaceGenerator(ulong sequence, ulong? track, long start, long end, VideoGenerator generator) =>
        Change(() => session.PlaceGenerator(sequence, track, start, end, generator, overwrite: true));

    public ulong PlaceTitle(ulong sequence, ulong? track, long start, long end, string value,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        ulong clip = 0;
        Change(() => clip = session.PlaceTitle(sequence, track, start, end, value, overwrite: true, parameters));
        return clip;
    }

    public (int Width, int Height) TitleExtent(ulong node, Rational time) => session.TitleExtent(node, time);
    public (ulong Node, string Text)? Title(EffectGraph graph) => session.Title(graph);
    public void ReviseTitle(EffectGraph graph, string original, string value) =>
        Change(() => session.ReviseTitle(graph, original, value));

    public EditorSession.Overlay? OpenOverlay(EffectGraph graph, ulong node) => session.OpenOverlay(graph, node);
    public void RecordOverlayEdit()
    {
        Revision++;
        dirty = true;
        journal.Invalidate();
        Edited?.Invoke();
    }

    public double PublishOpenFxProject(ulong? sequence) => session.PublishOpenFxProject(sequence);

    public Captions ReadCaptions(ulong sequence) => session.ReadCaptions(sequence);
    public void ConvertTitles(ulong sequence, ulong[] clips, Guid? track, string language) =>
        Change(session.PrepareTitleConversion(sequence, clips, track, language));

    public void ReplaceCaptions(ulong sequence, Captions before, Captions after)
    {
        // The native compare-and-swap validates even an unchanged proposal.
        // Stale or identical snapshots must not publish a new undo branch.
        EnsureChangeAllowed();
        session.ReplaceCaptions(sequence, before, after);
        if (!before.ContentEquals(after)) RecordChange();
    }

    public Multicam? CameraAt(ulong sequence, Rational time) => session.CameraAt(sequence, time);

    public Task<DisplayFrame> RenderAngleAsync(Multicam state, Angle angle, Rational time,
        CameraGrid grid, CancellationToken cancel, bool forcePq = false) =>
        Track(session.RenderAngleAsync(state, angle, time, grid.FrameWidth, grid.FrameHeight, cancel, forcePq));

    public void AddTrack(ulong sequence, TrackMedia media)
    {
        session.SelectSequence(sequence);
        Change(() => session.AddTrack(media));
    }

    public void SetTrack(ulong track, TrackSwitch control, bool value) =>
        Change(() => session.SetTrack(track, control, value));

    public ClipTrim PlanTrim(ulong sequence, ulong clip, bool head) => session.PlanTrim(sequence, clip, head);
    public void Trim(ClipTrim plan, long frame) => Change(() => plan.Apply(session, frame));

    // The timeline already expanded explicit clicks to their linked partners.
    // Expanding a range selection again would edit disabled target tracks.
    public ClipMove PlanMove(ulong sequence, IEnumerable<ulong> clips) => session.PlanMove(sequence, clips, followLinks: false);
    public void Move(ClipMove plan, long delta, ClipMove.Transfer? transfer = null,
        (Captions Before, Captions After)? captions = null) => Change(() => plan.Apply(session, delta, transfer, captions));

    public ulong[] LinkedSelection(ulong sequence, IEnumerable<ulong> clips) =>
        session.LinkedSelection(sequence, clips);

    public IReadOnlyList<ulong> LinkedBlocks(ulong clip) => session.LinkedBlocks(clip);
    public ClipLinkSelection ResolveClipLinks(ulong sequence, IEnumerable<ulong> clips) =>
        session.ResolveClipLinks(sequence, clips);

    public bool CanRestoreCameraAudio(ulong host, ulong[] clips) => session.CanRestoreCameraAudio(host, clips);
    public void RestoreCameraAudio(ulong host, ulong[] clips) => Change(() => session.RestoreCameraAudio(host, clips));

    public void EditClips(ulong sequence, ulong[] clips, ClipAction action) =>
        Change(() => session.EditClips(sequence, clips, action));

    public void DeleteSelection(ulong sequence, ulong[] clips, Guid[] cues, bool ripple) =>
        Change(() => session.DeleteSelection(sequence, clips, cues, ripple));

    public void DeleteClips(ulong sequence, ulong[] clips, bool ripple = false) =>
        Change(() => session.DeleteClips(sequence, clips, ripple));

    public void Split(ulong sequence, IReadOnlySet<ulong> targets, long frame) =>
        Change(() => session.SplitTargets(sequence, targets, frame));

    private void CheckDestinations(ulong sequence, bool video, bool audio)
    {
        if (Tracks(sequence).Any(t => t.Locked && t.Index == 0 &&
            ((video && t.Media == TrackMedia.Video) || (audio && t.Media == TrackMedia.Audio))))
            throw new InvalidOperationException("Destination track locked");
    }

    public int AudioStreamCount(ulong id) => session.AudioStreamCount(id);
    public Rational? SourceTimecode(ulong id) => session.SourceTimecode(id);

    public ulong CreateMulticam(Sequence? sequence, ulong[] sources, string name, double[]? offsets = null)
    {
        bool reuse = sequence is { } current && Length(current.Id).Numerator == 0 &&
            !Tracks(current.Id).Any(t => t.Blocks.Count != 0);
        if (reuse)
            CheckDestinations(sequence!.Value.Id, true,
                sources.Length > 0 && Sources.Any(f => f.Id == sources[0] && f.HasAudio));
        ulong host = 0;
        Change(() => host = session.CreateMulticam(sequence, sources, name, offsets));
        return host;
    }

    public void CreateMulticam(ulong sequence, ulong[] sources, string name)
    {
        CheckDestinations(sequence, true, sources.Length > 0 && Sources.Any(f => f.Id == sources[0] && f.HasAudio));
        Change(() => session.CreateMulticam(sequence, sources, name));
    }

    public void SwitchAngle(ulong sequence, Rational time, int index, bool cut)
    {
        EnsureChangeAllowed();
        var camera = CameraAt(sequence, time) ?? throw new InvalidOperationException("Missing camera clip");
        if ((uint)index >= camera.Angles.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (camera.Current == index) return;
        var linked = session.LinkedBlocks(camera.Clip);
        if (Tracks(sequence).Any(t => t.Locked && t.Blocks.Any(b => b.Id == camera.Clip || linked.Contains(b.Id))))
            throw new InvalidOperationException("Camera track locked");
        Change(() => session.SwitchAngle(sequence, time, index, cut));
    }

    public void Append(ulong sequence, Footage source, long start, long end, long sourceStart = 0)
    {
        CheckDestinations(sequence, source.Width > 0, source.HasAudio);
        session.SelectSequence(sequence);
        if (source.Width > 0 && source.HasAudio)
            Change(() => session.PlaceLinked(source.Id, start, end, sourceStart));
        else if (source.HasAudio)
            Change(() => session.PlaceAudio(source.Id, 0, start, end, sourceStart));
        else
            Change(() => session.PlaceVideo(source.Id, 0, start, end, sourceStart));
    }

    /// <summary>Raised on the owning thread at a completed edit boundary.
    /// A library writer must capture this revision before the next edit,
    /// even if an older revision is still being committed remotely.</summary>
    public event Action? Edited;

    private void Change(Action edit)
    {
        BeginChange();
        edit();
        Edited?.Invoke();
    }

    private void RecordChange()
    {
        BeginChange();
        Edited?.Invoke();
    }

    private void EnsureChangeAllowed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Extension transaction in progress");
    }

    private void BeginChange()
    {
        EnsureChangeAllowed();
        // A native command can fail after committing. Never retry implicitly.
        Revision++;
        dirty = true;
        journal.Invalidate();
    }

    public ulong Create(Sequence format)
    {
        ulong id = 0;
        Change(() => id = session.CreateSequence(format.Name, format.Width, format.Height,
            format.FrameRate, format.Interlaced));
        return id;
    }

    public void Apply(Sequence format) => Change(() => session.SetSequenceProperties(format));
    private Task<bool>? generating;
    public ProxyStatus Proxy(ulong id) => session.Proxy(id);
    public void EnableProxy(ulong id, bool enabled) => Change(() => session.EnableProxy(id, enabled));

    public Task<bool> GenerateProxyAsync(ulong id, string cache, CancellationToken cancel)
    {
        if (generating is { IsCompleted: false }) throw new InvalidOperationException("Proxy already running");
        Change(() => generating = Track(session.GenerateProxyAsync(id, cache, cancel)));
        return generating!;
    }

    // Completion mutates proxy metadata without issuing an edit notice.
    // Invalidate on the document thread even if a save happened during encoding.
    public void ObserveProxy()
    {
        if (disposed || extensionGroup || generating is not { IsCompleted: true }) return;
        generating = null;
        Revision++;
        dirty = true;
        journal.Invalidate();
        Edited?.Invoke();
    }

    public AudioChain AudioEffects(ulong sequence, ulong clip) => session.AudioEffects(sequence, clip);
    public void AppendAudio(AudioChain chain, string type) => Change(() => session.AppendAudio(chain, type));
    public void MoveAudio(AudioChain chain, int index, int destination) =>
        Change(() => session.MoveAudio(chain, index, destination));
    public void SetSidechain(AudioChain view, int index, ulong? track) =>
        Change(() => session.SetSidechain(view, index, track));
    public void SetClipGain(AudioChain view, double gain) => Change(() => session.SetClipGain(view, gain));
    public void SetClipPan(AudioChain view, double pan) => Change(() => session.SetClipPan(view, pan));
    public void SetClipFades(AudioChain view, Rational fadeIn, Rational fadeOut) =>
        Change(() => session.SetClipFades(view, fadeIn, fadeOut));
    public void ClipGainKey(AudioChain view, Rational time, double? value, CurveMode mode = CurveMode.Linear) =>
        Change(() => session.ClipGainKey(view, time, value, mode));
    public void AudioKey(AudioChain chain, int index, Rational time, double? value, CurveMode mode = CurveMode.Linear) =>
        Change(() => session.AudioKey(chain, index, time, value, mode));
    public void RemoveAudio(AudioChain chain, int index) => Change(() => session.RemoveAudio(chain, index));
    public void EnableAudio(AudioChain chain, int index, bool enabled) => Change(() => session.EnableAudio(chain, index, enabled));
    public void SetAudioValue(AudioChain chain, int index, string id, double value) =>
        Change(() => session.SetAudioValue(chain, index, id, value));

    public EffectGraph Graph(ulong sequence, ulong clip) => session.Graph(sequence, clip);
    public IReadOnlyList<EffectParameter> Parameters(EffectGraph graph, ulong node) => session.Parameters(graph, node);
    public IReadOnlyList<EffectParameter> InspectorParameters(EffectGraph graph, ulong node) =>
        session.Parameters(graph, node, includeButtons: true);
    public void PushParameterButton(EffectGraph graph, ulong node, string id) =>
        ChangeParameter(() => session.PushParameterButton(graph, node, id));

    public void SetParameter(EffectGraph graph, ulong node, EffectParameter field, string text,
        Rational? time = null, CurveMode mode = CurveMode.Linear) =>
        ChangeParameter(() => session.SetParameter(graph, node, field.Id, field.Element, text, time, mode));

    // Managed validation errors occur before RunEdit. Do not turn them
    // into journal entries that discard a redo branch. A native EditException
    // can still mean that the edit committed before a later failure.
    private void ChangeParameter(Action action)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Extension transaction in progress");
        try { action(); }
        catch (EditException)
        {
            Revision++;
            dirty = true;
            journal.Invalidate();
            throw;
        }
        Revision++;
        dirty = true;
        journal.Invalidate();
        Edited?.Invoke();
    }
    public void RemoveKey(EffectGraph graph, ulong node, EffectParameter field, Rational time) =>
        Change(() => session.RemoveKey(graph, node, field.Id, field.Element, time));

    public void AddMixNode(EffectGraph graph, string type) => Change(() => session.AddMixNode(graph, type));
    public void RemoveMixNode(EffectGraph graph, ulong id) => Change(() => session.RemoveMixNode(graph, id));
    public void InsertEffect(EffectGraph graph, string type) => Change(() => session.InsertEffect(graph, type));
    public void ChangeEffect(EffectGraph graph, ulong id, EditOperation op, int index = 0, bool enabled = true) =>
        Change(() => session.ChangeEffect(graph, id, op, index, enabled));
    public void Connect(EffectGraph graph, ulong from, ulong to, string input) =>
        Change(() => session.Connect(graph, from, to, input));
    public void Disconnect(EffectGraph graph, GraphEdge edge) => Change(() => session.Disconnect(graph, edge));

    public void Import(string path) => Change(() => session.Import(path));
    /// <summary>Replace a clean, quiescent document from an already verified
    /// history image. Native commands reference the old graph and must go.</summary>
    public void RestoreRevision(byte[] data)
    {
        if (disposed || dirty || extensionGroup || SavedPath != null || workers.Any(t => !t.IsCompleted))
            throw new InvalidOperationException("Project is busy");
        var next = EditorSession.RestoreOve(data);
        RecoveryJournal replacement;
        try
        {
            replacement = new(next, recoveryDirectory, TimeSpan.FromSeconds(20));
        }
        catch { next.Dispose(); throw; }
        var old = session;
        var previous = journal;
        EditHistory.Clear();
        session = next;
        journal = replacement;
        workers.Clear();
        Revision++;
        dirty = true;
        try { previous.Close(discard: true); }
        finally
        {
            previous.Dispose();
            old.Dispose();
            Edited?.Invoke();
        }
    }

    public void Undo() => Change(EditHistory.Undo);
    public void Redo() => Change(EditHistory.Redo);
    public bool Tick() => !extensionGroup && dirty && journal.Tick();
    public bool Flush()
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        ObserveProxy();
        return dirty && journal.Flush();
    }

    // Each edit has a distinct image, even when another write is in flight.
    // Keep the newest local recovery point until the writer acknowledges it.
    public byte[] LibraryCheckpoint()
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        return journal.Checkpoint(true) ?? session.CaptureOve();
    }

    public byte[] LibraryCopy()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        return session.CaptureOve();
    }

    // A newer edit can arrive while the isolated writer is committing an
    // older checkpoint. Acknowledge only the exact state which was sent.
    public void AcknowledgeLibrarySave(long revision)
    {
        ObserveProxy();
        if (!extensionGroup && Revision == revision && SavedPath == null) dirty = false;
    }

    public void ExportOve(string path, ExportReplacement? replacement)
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        journal.ExportOve(path, replacement);
    }

    public void SaveCopy(string path, ExportReplacement? replacement = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SaveCore(path, replacement);
    }

    public void Save() => SaveCore(null);

    private void SaveCore(string? path, ExportReplacement? replacement = null)
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        ObserveProxy();
        if (path == null) journal.Save();
        else journal.SaveCopy(path, replacement);
        dirty = false;
    }

    public void Dispose()
    {
        if (disposed) return;
        EndParameterGesture(false);
        if (extensionGroup) FinishExtensionGroup(false);
        // Each caller observes its own result. During shutdown we only need
        // the native handles released before tearing down the process.
        Task.WhenAll(workers).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        workers.Clear();
        Flush();
        disposed = true;
        try { journal.Close(discard: !dirty); }
        finally
        {
            journal.Dispose();
            EditHistory.Clear();
            session.Dispose();
            Interlocked.Exchange(ref active, 0);
        }
    }
}
