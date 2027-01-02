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
    /// <summary>Adopt the library’s display name without creating a project edit.</summary>
    public void AcknowledgeLibraryName(string name) => libraryName = name;
    /// <summary>Rename the embedded project and drop the library override so the copy shows its own
    /// name.</summary>
    public void RenameCopy(string name) => Change(() =>
    {
        session.SetProjectName(name);
        libraryName = null;
    });

    /// <summary>Claim exclusive document ownership for the session and attach its recovery
    /// journal.</summary>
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
    /// <summary>Retain outstanding native operations for shutdown without extending the lifetime of
    /// completed tasks.</summary>
    private Task<T> Track<T>(Task<T> work)
    {
        workers.RemoveAll(static t => t.IsCompleted);
        workers.Add(work);
        return work;
    }

    private Task? export, exchange;

    public ulong? NestedSequence(ulong clip) => session.NestedSequence(clip);

    public ulong ImportSequences(EditorSession.ImportResult source, string name, ulong? parent)
    {
        // A rejected source (for example an empty OVE) must not dirty the project.
        EnsureChangeAllowed();
        ulong folder = session.ImportSequences(source, name, parent);
        RecordChange();
        return folder;
    }

    /// <summary>Track interchange export until it releases the document, including cancellation and
    /// replacement checks.</summary>
    public Task ExportTimelineAsync(string path, CancellationToken cancel, ExportReplacement? replacement = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (export is { IsCompleted: false }) throw new InvalidOperationException("Export already running");
        var work = session.ExportTimelineAsync(path, cancel, replacement);
        workers.RemoveAll(static t => t.IsCompleted);
        workers.Add(work);
        return exchange = export = work;
    }

    /// <summary>Keep the session alive through media export and forward progress and cancellation to the
    /// encoder.</summary>
    public Task ExportAsync(ulong id, string path, ExportPreset preset, IProgress<double> progress, CancellationToken cancel,
        bool burnCaptions = true, VideoQuality? quality = null, ExportSettings? settings = null, Task? start = null,
        ExportReplacement? replacement = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (exchange is { IsCompleted: false }) throw new InvalidOperationException("Export already running");
        var work = session.ExportAsync(id, path, preset, burnCaptions, progress, cancel, quality, settings, start, replacement);
        return TrackExport(work);
    }

    public Task ExportEffects(string path, Func<Action> freeze, Task start, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (exchange is { IsCompleted: false }) throw new InvalidOperationException("Export already running");
        return TrackExport(session.QueueComposition(path, freeze, start, cancel));
    }

    private Task TrackExport(Task work)
    {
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
    /// <summary>Mark recovery data stale after rewriting media paths so reopening resolves the new
    /// locations.</summary>
    public void RelocatePathPrefix(string source, string target)
    {
        EnsureChangeAllowed();
        session.RelocatePathPrefix(source, target);
        RecordChange();
    }
    /// <summary>Read the still’s original dimensions when the clip has a fixed raster.</summary>
    public (int Width, int Height)? StillExtent(ulong clip) => session.StillExtent(clip);
    /// <summary>Snapshot the tracks belonging to a specific sequence rather than relying on the active
    /// selection.</summary>
    public IReadOnlyList<TimelineTrack> Tracks(ulong sequence) => session.Tracks(sequence);
    /// <summary>Read duration as rational time before choosing a display or sample grid.</summary>
    public Rational Length(ulong sequence) => session.SequenceLength(sequence);
    /// <summary>Request a shareable image. The caller owns any external image returned instead of CPU
    /// pixels.</summary>
    public Task<DisplayFrame> RenderSharedAsync(ulong id, Rational time, int width, int height, CancellationToken cancel) =>
        Track(session.RenderSharedAsync(id, time, width, height, cancel));

    /// <summary>Render into caller-provided storage that must remain available until completion.</summary>
    public Task<DisplayFrame> RenderIntoAsync(ulong id, Rational time, int width, int height, float[] buffer, CancellationToken cancel) =>
        Track(session.RenderIntoAsync(id, time, width, height, buffer, cancel));

    /// <summary>Request a standalone preview without requiring a reusable destination from the
    /// caller.</summary>
    public Task<DisplayFrame> RenderAsync(ulong id, Rational time, int width, int height, CancellationToken cancel) =>
        Track(session.RenderAsync(id, time, width, height, cancel));

    /// <summary>Track source thumbnail work alongside viewer renders so shutdown cannot free the project
    /// early.</summary>
    public Task<DisplayFrame> ThumbnailAsync(VideoSource source, int width, int height, CancellationToken cancel) =>
        Track(session.ThumbnailAsync(source.Footage, source.MediaIn, width, height, cancel));

    /// <summary>Mix a sample-frame range for the playback device, independent of video frame
    /// boundaries.</summary>
    public Task<float[]> MixAsync(ulong id, long start, int frames, CancellationToken cancel) =>
        Track(session.MixAsync(id, start, frames, cancel));

    /// <summary>Place the recorded take on its intended track as a document edit.</summary>
    public void PlaceRecording(ulong sequence, ulong track, long start, Recording take) =>
        Change(() => session.PlaceRecording(sequence, track, start, take));

    /// <summary>Insert a file-backed reference tone at the requested sequence position.</summary>
    public void PlaceTestTone(ulong sequence, long start, string path, ExportReplacement? replacement = null) =>
        Change(() => session.PlaceTestTone(sequence, start, path, replacement));

    /// <summary>Place generated video over the specified interval, allowing automatic track
    /// choice.</summary>
    public void PlaceGenerator(ulong sequence, ulong? track, long start, long end, VideoGenerator generator) =>
        Change(() => session.PlaceGenerator(sequence, track, start, end, generator, overwrite: true));

    /// <summary>Insert a text clip with optional initial parameters and return its identifier.</summary>
    public ulong PlaceTitle(ulong sequence, ulong? track, long start, long end, string value,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        ulong clip = 0;
        Change(() => clip = session.PlaceTitle(sequence, track, start, end, value, overwrite: true, parameters));
        return clip;
    }

    /// <summary>Measure the title at the requested time so animated dimensions are reflected.</summary>
    public (int Width, int Height) TitleExtent(ulong node, Rational time) => session.TitleExtent(node, time);
    /// <summary>Locate editable text and its node together, returning null for a graph without a
    /// title.</summary>
    public (ulong Node, string Text)? Title(EffectGraph graph) => session.Title(graph);
    /// <summary>Pass the original text along with its replacement to detect stale edits.</summary>
    public void ReviseTitle(EffectGraph graph, string original, string value) =>
        Change(() => session.ReviseTitle(graph, original, value));

    /// <summary>Request an interactive overlay only when the selected node provides one.</summary>
    public EditorSession.Overlay? OpenOverlay(EffectGraph graph, ulong node) => session.OpenOverlay(graph, node);
    /// <summary>Publish the revision of an overlay edit already performed by the plug-in.</summary>
    public void RecordOverlayEdit()
    {
        Revision++;
        dirty = true;
        journal.Invalidate();
        Edited?.Invoke();
    }

    /// <summary>Publish host project properties for the chosen sequence to OpenFX.</summary>
    public double PublishOpenFxProject(ulong? sequence) => session.PublishOpenFxProject(sequence);

    /// <summary>Capture the caption state used as the expected version for subsequent edits.</summary>
    public Captions ReadCaptions(ulong sequence) => session.ReadCaptions(sequence);
    /// <summary>Prepare the title conversion before entering the document mutation boundary.</summary>
    public void ConvertTitles(ulong sequence, ulong[] clips, Guid? track, string language) =>
        Change(session.PrepareTitleConversion(sequence, clips, track, language));

    /// <summary>Validate the expected caption snapshot in the engine and publish only a real content
    /// change.</summary>
    public void ReplaceCaptions(ulong sequence, Captions before, Captions after)
    {
        // The native compare-and-swap validates even an unchanged proposal.
        // Stale or identical snapshots must not publish a new undo branch.
        EnsureChangeAllowed();
        session.ReplaceCaptions(sequence, before, after);
        if (!before.ContentEquals(after)) RecordChange();
    }

    /// <summary>Resolve the multicam host covering the requested sequence time, if present.</summary>
    public Multicam? CameraAt(ulong sequence, Rational time) => session.CameraAt(sequence, time);

    /// <summary>Request one angle at the dimensions used by the camera grid.</summary>
    public Task<DisplayFrame> RenderAngleAsync(Multicam state, Angle angle, Rational time,
        CameraGrid grid, CancellationToken cancel, bool forcePq = false) =>
        Track(session.RenderAngleAsync(state, angle, time, grid.FrameWidth, grid.FrameHeight, cancel, forcePq));

    /// <summary>Select the destination sequence before invoking the session’s track command.</summary>
    public void AddTrack(ulong sequence, TrackMedia media)
    {
        session.SelectSequence(sequence);
        Change(() => session.AddTrack(media));
    }

    /// <summary>Record a track switch change in the same revision stream as clip edits.</summary>
    public void SetTrack(ulong track, TrackSwitch control, bool value) =>
        Change(() => session.SetTrack(track, control, value));

    /// <summary>Capture the starting edge state once so pointer motion can use absolute frame
    /// positions.</summary>
    public ClipTrim PlanTrim(ulong sequence, ulong clip, bool head) => session.PlanTrim(sequence, clip, head);
    /// <summary>Commit a planned edge adjustment at the chosen sequence frame.</summary>
    public void Trim(ClipTrim plan, long frame) => Change(() => plan.Apply(session, frame));

    // The timeline already expanded explicit clicks to their linked partners.
    // Expanding a range selection again would edit disabled target tracks.
    /// <summary>Plan exactly the supplied selection. Link expansion belongs to the selection
    /// step.</summary>
    public ClipMove PlanMove(ulong sequence, IEnumerable<ulong> clips) => session.PlanMove(sequence, clips, followLinks: false);
    /// <summary>Apply the frame displacement, optional track transfer and accompanying caption edits
    /// together.</summary>
    public void Move(ClipMove plan, long delta, ClipMove.Transfer? transfer = null,
        (Captions Before, Captions After)? captions = null) => Change(() => plan.Apply(session, delta, transfer, captions));

    /// <summary>Expand selected clips to their linked counterparts within the sequence.</summary>
    public ulong[] LinkedSelection(ulong sequence, IEnumerable<ulong> clips) =>
        session.LinkedSelection(sequence, clips);

    /// <summary>Read the clips linked to a single block for lock checks and selection.</summary>
    public IReadOnlyList<ulong> LinkedBlocks(ulong clip) => session.LinkedBlocks(clip);
    /// <summary>Determine which link operation the current selection supports before enabling a menu
    /// command.</summary>
    public ClipLinkSelection ResolveClipLinks(ulong sequence, IEnumerable<ulong> clips) =>
        session.ResolveClipLinks(sequence, clips);

    /// <summary>Check whether the selected camera clips have restorable source audio.</summary>
    public bool CanRestoreCameraAudio(ulong host, ulong[] clips) => session.CanRestoreCameraAudio(host, clips);
    /// <summary>Rebuild audio for the selected camera clips as one document change.</summary>
    public void RestoreCameraAudio(ulong host, ulong[] clips) => Change(() => session.RestoreCameraAudio(host, clips));

    /// <summary>Dispatch a selection-wide clip command through the document revision boundary.</summary>
    public void EditClips(ulong sequence, ulong[] clips, ClipAction action) =>
        Change(() => session.EditClips(sequence, clips, action));

    /// <summary>Remove clips and caption cues together, optionally closing the vacated time.</summary>
    public void DeleteSelection(ulong sequence, ulong[] clips, Guid[] cues, bool ripple) =>
        Change(() => session.DeleteSelection(sequence, clips, cues, ripple));

    /// <summary>Delete video or audio clips with gaps preserved unless ripple is requested.</summary>
    public void DeleteClips(ulong sequence, ulong[] clips, bool ripple = false) =>
        Change(() => session.DeleteClips(sequence, clips, ripple));

    /// <summary>Cut only the targeted tracks at a shared sequence frame.</summary>
    public void Split(ulong sequence, IReadOnlySet<ulong> targets, long frame) =>
        Change(() => session.SplitTargets(sequence, targets, frame));

    /// <summary>Check locks on the first destination of each media kind that the placement will actually
    /// use.</summary>
    private void CheckDestinations(ulong sequence, bool video, bool audio)
    {
        if (Tracks(sequence).Any(t => t.Locked && t.Index == 0 &&
            ((video && t.Media == TrackMedia.Video) || (audio && t.Media == TrackMedia.Audio))))
            throw new InvalidOperationException("Destination track locked");
    }

    /// <summary>Count audio streams available for source selection or synchronization.</summary>
    public int AudioStreamCount(ulong id) => session.AudioStreamCount(id);
    /// <summary>Return embedded source timecode when available so callers can distinguish missing metadata
    /// from zero.</summary>
    public Rational? SourceTimecode(ulong id) => session.SourceTimecode(id);

    /// <summary>Reuse an empty sequence when eligible and return the multicam host created with the
    /// supplied offsets.</summary>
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

    /// <summary>Place the camera set in an existing sequence after checking its video and applicable audio
    /// destinations.</summary>
    public void CreateMulticam(ulong sequence, ulong[] sources, string name)
    {
        CheckDestinations(sequence, true, sources.Length > 0 && Sources.Any(f => f.Id == sources[0] && f.HasAudio));
        Change(() => session.CreateMulticam(sequence, sources, name));
    }

    /// <summary>Skip an already active angle and check linked track locks before switching or
    /// cutting.</summary>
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

    /// <summary>Choose linked, audio-only or video-only placement from the streams present in the
    /// source.</summary>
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

    /// <summary>Invalidate older snapshots before mutation and notify subscribers only after the command
    /// returns.</summary>
    private void Change(Action edit)
    {
        BeginChange();
        edit();
        Edited?.Invoke();
    }

    /// <summary>Publish a change already applied by a command that first had to determine whether anything
    /// changed.</summary>
    private void RecordChange()
    {
        BeginChange();
        Edited?.Invoke();
    }

    /// <summary>Keep unrelated commands out of an open extension transaction.</summary>
    private void EnsureChangeAllowed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Extension transaction in progress");
    }

    /// <summary>Advance the revision before calling native code because an error can arrive after a
    /// commit.</summary>
    private void BeginChange()
    {
        EnsureChangeAllowed();
        // A native command can fail after committing. Never retry implicitly.
        Revision++;
        dirty = true;
        journal.Invalidate();
    }

    /// <summary>Create a sequence using the supplied geometry, field order and time base and return its
    /// ID.</summary>
    public ulong Create(Sequence format)
    {
        ulong id = 0;
        Change(() => id = session.CreateSequence(format.Name, format.Width, format.Height,
            format.FrameRate, format.Interlaced));
        return id;
    }

    /// <summary>Update the existing sequence identified by the format record.</summary>
    public void Apply(Sequence format) => Change(() => session.SetSequenceProperties(format));
    private Task<bool>? generating;
    /// <summary>Read proxy availability separately from the user’s preference to play it.</summary>
    public ProxyStatus Proxy(ulong id) => session.Proxy(id);
    public bool IsStillSource(ulong id) => session.IsStillSource(id);
    /// <summary>Record the per-source choice of proxy or original.</summary>
    public void EnableProxy(ulong id, bool enabled) => Change(() => session.EnableProxy(id, enabled));

    /// <summary>Start a single proxy job whose completion must be observed on the document
    /// thread.</summary>
    public Task<bool> GenerateProxyAsync(ulong id, string cache, CancellationToken cancel)
    {
        if (generating is { IsCompleted: false }) throw new InvalidOperationException("Proxy already running");
        Change(() => generating = Track(session.GenerateProxyAsync(id, cache, cancel)));
        return generating!;
    }

    // Completion mutates proxy metadata without issuing an edit notice.
    // Invalidate on the document thread even if a save happened during encoding.
    /// <summary>Fold a completed proxy task into the document revision outside an extension
    /// transaction.</summary>
    public void ObserveProxy()
    {
        if (disposed || extensionGroup || generating is not { IsCompleted: true }) return;
        generating = null;
        Revision++;
        dirty = true;
        journal.Invalidate();
        Edited?.Invoke();
    }

    /// <summary>Snapshot a clip’s audio processing chain for indexed edits.</summary>
    public AudioChain AudioEffects(ulong sequence, ulong clip) => session.AudioEffects(sequence, clip);
    /// <summary>Add an effect after the current clip processors.</summary>
    public void AppendAudio(AudioChain chain, string type) => Change(() => session.AppendAudio(chain, type));
    /// <summary>Change processing order using positions in the supplied chain.</summary>
    public void MoveAudio(AudioChain chain, int index, int destination) =>
        Change(() => session.MoveAudio(chain, index, destination));
    /// <summary>Route another track into the processor or clear the route with null.</summary>
    public void SetSidechain(AudioChain view, int index, ulong? track) =>
        Change(() => session.SetSidechain(view, index, track));
    /// <summary>Set the clip’s base gain independently of individual effect settings.</summary>
    public void SetClipGain(AudioChain view, double gain) => Change(() => session.SetClipGain(view, gain));
    /// <summary>Update the clip’s stereo placement through the document edit boundary.</summary>
    public void SetClipPan(AudioChain view, double pan) => Change(() => session.SetClipPan(view, pan));
    /// <summary>Apply both fade durations together in rational time.</summary>
    public void SetClipFades(AudioChain view, Rational fadeIn, Rational fadeOut) =>
        Change(() => session.SetClipFades(view, fadeIn, fadeOut));
    /// <summary>Set a clip gain key at the specified time or remove it with a null value.</summary>
    public void ClipGainKey(AudioChain view, Rational time, double? value, CurveMode mode = CurveMode.Linear) =>
        Change(() => session.ClipGainKey(view, time, value, mode));
    /// <summary>Edit automation on the indexed processor independently of clip gain.</summary>
    public void AudioKey(AudioChain chain, int index, Rational time, double? value, CurveMode mode = CurveMode.Linear) =>
        Change(() => session.AudioKey(chain, index, time, value, mode));
    /// <summary>Delete the indexed processor, invalidating subsequent indices in the old view.</summary>
    public void RemoveAudio(AudioChain chain, int index) => Change(() => session.RemoveAudio(chain, index));
    /// <summary>Bypass or restore a processor while retaining its settings.</summary>
    public void EnableAudio(AudioChain chain, int index, bool enabled) => Change(() => session.EnableAudio(chain, index, enabled));
    /// <summary>Address a static processor parameter by chain index and parameter ID.</summary>
    public void SetAudioValue(AudioChain chain, int index, string id, double value) =>
        Change(() => session.SetAudioValue(chain, index, id, value));

    /// <summary>Capture the clip graph used to identify nodes and edges during inspector edits.</summary>
    public EffectGraph Graph(ulong sequence, ulong clip) => session.Graph(sequence, clip);
    /// <summary>List value-bearing inputs for the requested graph node.</summary>
    public IReadOnlyList<EffectParameter> Parameters(EffectGraph graph, ulong node) => session.Parameters(graph, node);
    /// <summary>Include action buttons alongside editable values for the interactive inspector.</summary>
    public IReadOnlyList<EffectParameter> InspectorParameters(EffectGraph graph, ulong node) =>
        session.Parameters(graph, node, includeButtons: true);
    /// <summary>Dispatch a momentary plug-in action through parameter edit error handling.</summary>
    public void PushParameterButton(EffectGraph graph, ulong node, string id) =>
        ChangeParameter(() => session.PushParameterButton(graph, node, id));

    /// <summary>Edit the specified parameter element, using a timed key when a time is supplied.</summary>
    public void SetParameter(EffectGraph graph, ulong node, EffectParameter field, string text,
        Rational? time = null, CurveMode mode = CurveMode.Linear) =>
        ChangeParameter(() => session.SetParameter(graph, node, field.Id, field.Element, text, time, mode));

    // Managed validation errors occur before RunEdit. Do not turn them
    // into journal entries that discard a redo branch. A native EditException
    // can still mean that the edit committed before a later failure.
    /// <summary>Invalidate potentially committed native edits on EditException, notifying listeners only on
    /// success.</summary>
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
    /// <summary>Remove the key for one parameter element at the exact rational time.</summary>
    public void RemoveKey(EffectGraph graph, ulong node, EffectParameter field, Rational time) =>
        Change(() => session.RemoveKey(graph, node, field.Id, field.Element, time));

    /// <summary>Add a mixer node to the clip graph independently of the linear effect stack.</summary>
    public void AddMixNode(EffectGraph graph, string type) => Change(() => session.AddMixNode(graph, type));
    /// <summary>Remove the mixer identified by node ID from the supplied graph.</summary>
    public void RemoveMixNode(EffectGraph graph, ulong id) => Change(() => session.RemoveMixNode(graph, id));
    /// <summary>Insert an effect by its registered type within the document’s change boundary.</summary>
    public void InsertEffect(EffectGraph graph, string type) => Change(() => session.InsertEffect(graph, type));
    /// <summary>Apply the requested stack operation to a specific effect instance.</summary>
    public void ChangeEffect(EffectGraph graph, ulong id, EditOperation op, int index = 0, bool enabled = true) =>
        Change(() => session.ChangeEffect(graph, id, op, index, enabled));
    /// <summary>Route one node’s output to a named input on another node.</summary>
    public void Connect(EffectGraph graph, ulong from, ulong to, string input) =>
        Change(() => session.Connect(graph, from, to, input));
    /// <summary>Remove the exact connection captured by the graph view.</summary>
    public void Disconnect(EffectGraph graph, GraphEdge edge) => Change(() => session.Disconnect(graph, edge));

    /// <summary>Import a source through the same recovery and revision boundary as timeline
    /// edits.</summary>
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

    /// <summary>Publish the restored state as a new document revision so older asynchronous results cannot
    /// match.</summary>
    public void Undo() => Change(EditHistory.Undo);
    /// <summary>Reapply the next history entry and advance the document revision.</summary>
    public void Redo() => Change(EditHistory.Redo);
    /// <summary>Run scheduled recovery only for dirty documents outside extension transactions.</summary>
    public bool Tick() => !extensionGroup && dirty && journal.Tick();
    /// <summary>Observe proxy completion before forcing pending recovery data to disk.</summary>
    public bool Flush()
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        ObserveProxy();
        return dirty && journal.Flush();
    }

    // Each edit has a distinct image, even when another write is in flight.
    // Keep the newest local recovery point until the writer acknowledges it.
    /// <summary>Capture bytes for the library writer while keeping a local recovery point until
    /// acknowledgement.</summary>
    public byte[] LibraryCheckpoint()
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        return journal.Checkpoint(true) ?? session.CaptureOve();
    }

    /// <summary>Serialize committed session state without acknowledging a library write.</summary>
    public byte[] LibraryCopy()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        return session.CaptureOve();
    }

    // A newer edit can arrive while the isolated writer is committing an
    // older checkpoint. Acknowledge only the exact state which was sent.
    /// <summary>Clear dirty state only when the acknowledged revision still represents this library
    /// document.</summary>
    public void AcknowledgeLibrarySave(long revision)
    {
        ObserveProxy();
        // A completed library write only covers its captured revision. The user may
        // already have made another edit or started a separate file-backed project.
        if (!extensionGroup && Revision == revision && SavedPath == null) dirty = false;
    }

    public void ExportOve(string path, ExportReplacement? replacement)
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        journal.ExportOve(path, replacement);
    }

    /// <summary>Write the committed document to a caller-specified path through the recovery
    /// journal.</summary>
    public void SaveCopy(string path, ExportReplacement? replacement = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SaveCore(path, replacement);
    }

    /// <summary>Persist to the destination already known to the journal.</summary>
    public void Save() => SaveCore(null);

    public void AttachOpenedFile(string path, byte[] opened) => journal.Attach(path, opened);
    public bool TryAutosave()
    {
        if (extensionGroup || !dirty || SavedPath == null || !journal.TrySave()) return false;
        dirty = false;
        return true;
    }
    public bool EditingGesture => extensionGroup;

    /// <summary>Keep dirty state until the journal successfully saves the complete transaction.</summary>
    private void SaveCore(string? path, ExportReplacement? replacement = null)
    {
        if (extensionGroup) throw new InvalidOperationException("Uncommitted extension edits");
        ObserveProxy();
        if (path == null) journal.Save();
        else journal.SaveCopy(path, replacement);
        dirty = false;
    }

    /// <summary>Roll back open gestures, wait for native users and preserve recovery data for unsaved edits
    /// before freeing the session.</summary>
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
