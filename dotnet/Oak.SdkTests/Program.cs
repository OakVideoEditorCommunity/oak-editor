using Oak.Application;
using Quercus;
using System.Runtime.InteropServices;

if (args is ["--generation", var pngFile, var mp4File]) { GenerationChecks.Run(pngFile, mp4File); return; }
if (args is ["--speech", var speechModel, var recording]) { SpeechChecks.Run(speechModel, recording); return; }
if (args is ["--mask", var blue512]) { MaskChecks.Run(blue512); return; }
if (args is ["--still", var imageFile]) { StillChecks.Run(imageFile); return; }
if (args is ["--check-preview-fd", var vkFile]) { SharedPreviewChecks.Run(vkFile); return; }
if (args is ["--bench-preview", .. var clipPaths]) { PreviewBenchmark.Run(clipPaths); return; }
if (args is ["--icc-adobe", var adobe]) { DisplayChecks.Run(adobe); return; }
if (args is ["--rust-mix-parity", var mixFolder]) { RustParity.Run(mixFolder, true); return; }
if (args is ["--rust-parity", var parityFolder]) { RustParity.Run(parityFolder); return; }
if (args is ["--exchange", var sourceFile, var exchangeFile]) { ExchangeChecks.Run(sourceFile, exchangeFile); return; }
if (args is ["--prores-ramp", var rampSource, var rampFile]) { ExportChecks.Ramp(rampSource, rampFile); return; }
if (args is ["--export", var exportSource, var destination, .. var remaining] && remaining.Length <= 1) { ExportChecks.Run(exportSource, destination, remaining.SingleOrDefault()); return; }
if (args is ["--shadertoy", var shaderWorker]) { OpenFxChecks.Shadertoy(shaderWorker); return; }
if (args is ["--ofx", var worker]) { OpenFxChecks.Run(worker); return; }
if (args is ["--layout"]) { Layout.Print(); return; }
if (args is ["--assistant-text", var titleRoot]) { TitleParameterChecks.Run(titleRoot); return; }
if (args is ["--legacy-gain", var legacyFile]) { AudioEffectChecks.Legacy(legacyFile); return; }
if (args is ["--graph", var graphFile]) { GraphChecks.Run(graphFile); return; }
if (args is ["--proxy", var inputFile, var blueFile]) { ProxyChecks.Run(inputFile, blueFile); return; }
if (args is ["--peaks", var waveFile]) { TrackChecks.Peaks(waveFile); return; }
if (args is ["--paste-targets", var pasteFile]) { TrackChecks.PasteTargets(pasteFile); return; }
if (args is ["--capture", var captureFile]) { RecordingChecks.Run(captureFile); return; }
if (args is ["--track-mixer", var trackFile]) { TrackAudioSessionTests.Run(); TrackMixerChecks.Run(Path.GetFullPath(trackFile)); return; }
if (args is ["--audio", var audioFile]) { AudioChecks.Run(Path.GetFullPath(audioFile)); return; }
if (args is ["--afv", var leftAudio, var rightAudio]) { AutonomousChecks.RoughCut(leftAudio); GraphChecks.Run(leftAudio); TrackChecks.Run(leftAudio); ProxyChecks.Run(leftAudio, rightAudio); CameraChecks.AudioFollow(leftAudio, rightAudio); return; }
if (args is ["--sdr", var sdr, var pq, var whitePq, var whiteHlg]) { TrackChecks.Color(sdr, pq, whitePq, whiteHlg); return; }
if (args is ["--folder-import", var mediaFile]) { MediaPlacementChecks.CheckFolderImport(mediaFile); return; }
if (args is ["--bin-removal", var binMedia]) { BinRoutingChecks.CheckRecursiveRemoval(binMedia); BinRoutingChecks.CheckBinTools(binMedia); return; }
if (args is ["--bin-routing", var monoFile, var stereoFile, var routedFile]) { BinRoutingChecks.Run(monoFile, stereoFile, routedFile); return; }
if (args is ["--angles", var firstAngle, var secondAngle]) { CameraChecks.Run(firstAngle, secondAngle); return; }

// Require a particular exception from an invalid SDK operation.
static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

if (Marshal.SizeOf<Rational>() != 16 || Marshal.OffsetOf<Rational>("Denominator") != 8)
    throw new Exception("Rational layout");
foreach (long frame in new long[] { 0, 1, 2, 99999, 1000000 })
{
    long sample = FrameTime.FirstSample(frame, new(30000, 1001));
    if (sample * 30000 / (48000 * 1001) != frame || (sample - 1) * 30000 >= frame * 48000 * 1001)
        throw new Exception("Fractional resume jitter");
}
ScopeChecks.Run();
LevelChecks.Run();
CaptionChecks.Run();
TextChecks.Run();
var rounded = FrameTime.SourceLength(new(67, 1000), new(30, 1));
if (FrameTime.Count(rounded, new(30, 1)) != 2 || FrameTime.Count(rounded, new(60, 1)) != 4 ||
    FrameTime.Count(rounded, new(25, 1)) != 2 || FrameTime.Count(default, new(30, 1)) != 0)
    throw new Exception("Coarse video duration");
var dir = Directory.CreateTempSubdirectory("oak-sdk-");
try
{
    AutonomousChecks.Run(Directory.CreateDirectory(Path.Combine(dir.FullName, "assistant")).FullName);
    TitleParameterChecks.Run(Directory.CreateDirectory(Path.Combine(dir.FullName, "assistant-title")).FullName);
    var file = Path.Combine(dir.FullName, "剪辑 🎬.ove");
    const string name = "素材 · 序列一 🎬";
    Expect<InvalidDataException>(() => EditorSession.Open(file).Dispose());
    using var session = EditorSession.Create();
    Expect<ArgumentException>(() => session.CreateSequence(" "));
    Task.Run(() => Expect<InvalidOperationException>(() => session.VideoSequences())).GetAwaiter().GetResult();
    using var initialEvents = session.Subscribe();
    ulong id = session.CreateSequence(name);
    if (!initialEvents.TryRead(out var notice) || notice.Operation != (uint)EditOperation.CreateSequence)
        throw new Exception("Default format creation was not reported");
    session.SelectSequence(id);
    if (session.CurrentSequence != id) throw new Exception("Selection");
    Expect<ArgumentOutOfRangeException>(() => session.SetVideoFormat(id, 1920, 1080, 30, 0));
    session.SetVideoFormat(id, 3840, 2160, 30000, 1001);
    // Verify sequence properties after reopening.
    void Verify(EditorSession editor)
    {
        var s = editor.VideoSequences().Single(v => v.Name == name);
        if (s.Width != 3840 || s.Height != 2160 ||
            s.FrameRate.Numerator != 30000 || s.FrameRate.Denominator != 1001)
            throw new Exception($"Unexpected sequence {s.Width}x{s.Height} {s.FrameRate.Numerator}/{s.FrameRate.Denominator}");
    }
    Verify(session);
    session.Save(file);
    session.Dispose();
    Expect<ObjectDisposedException>(() => session.VideoSequences());
    using var reopened = EditorSession.Open(file);
    Verify(reopened);
    Console.WriteLine("PASS: Unicode project and sequence, 4K 30000/1001, save/reopen and ownership checks");
}
finally { dir.Delete(true); }

if (args is not [var fixture, ..]) throw new ArgumentException("Expected a three-frame test clip");
BoundaryChecks.Run(Path.GetFullPath(fixture));
if (args.Length == 2)
{
    using var multi = EditorSession.Create();
    multi.Import(Path.GetFullPath(args[1]));
    var video = multi.MediaItems().Single();
    if (FrameTime.Count(video.Length, video.Rate) != 3) throw new Exception("Wrong video stream duration");
    EditHistory.Clear();
    Console.WriteLine("PASS: first video length excludes longer secondary video");
}
Expect<ArgumentOutOfRangeException>(() => new VideoDecoder(fixture, -1).Dispose());
Expect<InvalidDataException>(() => new VideoDecoder(fixture + ".missing").Dispose());
using var decoder = new VideoDecoder(fixture);
Expect<ArgumentOutOfRangeException>(() => decoder.DecodeRgbaFloat(default).Dispose());
using var first = decoder.DecodeRgbaFloat(new Rational(0, 30));
using var last = decoder.DecodeRgbaFloat(new Rational(2, 30));
using var middle = decoder.DecodeRgbaFloat(new Rational(1, 30));
decoder.Dispose();
Expect<ObjectDisposedException>(() => decoder.DecodeRgbaFloat(new Rational(1, 30)).Dispose());
// Inspect frame dimensions and channel values while pixels are borrowed.
void Check(VideoFrame frame, int red)
{
    frame.ReadPixels((pixels, stride) =>
    {
        if (frame.Width != 64 || frame.Height != 32 || stride < frame.Width * 4 ||
            pixels.Length != stride * frame.Height || Math.Round(pixels[0] * 1023) != red ||
            Math.Round(pixels[31 * stride + 4 * 63] * 1023) != red + 63)
            throw new Exception("Frame content or stride");
    });
}
Check(first, 80);
Check(middle, 104);
Check(last, 128);
Expect<IOException>(() => last.ReadPixels((pixels, stride) => throw new IOException()));
last.ReadPixels((pixels, stride) =>
{
    Task.Run(last.Dispose).GetAwaiter().GetResult();
    if (Math.Round(pixels[0] * 1023) != 128) throw new Exception("Expired frame");
});
Expect<ObjectDisposedException>(() => Check(last, 128));
Console.WriteLine("PASS: seek, high depth, row stride, frame lifetime, concurrent disposal");

EditHistory.Clear();
var work = Directory.CreateTempSubdirectory("oak-edits-");
try
{
    using var session = EditorSession.Create();
    using var events = session.Subscribe();
    using var cancelled = session.Subscribe();
    cancelled.Dispose();
    ulong seq = session.CreateSequence("草稿", 1920, 1080, new Rational(25, 1));
    var original = session.VideoSequences().Single(item => item.Id == seq);
    if (original.Width != 1920 || original.FrameRate.Numerator != 25 || original.Interlaced)
        throw new Exception("Initial sequence");
    var changed = original with { Name = "成片", Width = 3840, Height = 2160,
        FrameRate = new Rational(30000, 1001), Interlaced = true };
    session.SetSequenceProperties(changed);
    if (session.VideoSequences().Single(item => item.Id == seq) != changed ||
        !EditHistory.CanUndo || EditHistory.CanRedo || EditHistory.Name(EditHistory.Position - 1) != "Sequence Properties")
        throw new Exception("Single sequence properties command");
    if (!events.TryRead(out var created) || created.Operation != (uint)EditOperation.CreateSequence ||
        !events.TryRead(out var edited) || edited.Operation != (uint)EditOperation.SetSequenceParameters ||
        edited.Revision != EditHistory.Position || events.TryRead(out _) || cancelled.TryRead(out _))
        throw new Exception("Edit callbacks");
    long count = EditHistory.Count;
    session.SetSequenceProperties(changed);
    if (EditHistory.Count != count) throw new Exception("No-op created history");
    EditHistory.Undo();
    if (session.VideoSequences().Single(item => item.Id == seq) != original || !EditHistory.CanRedo)
        throw new Exception("Undo did not restore format");
    EditHistory.Redo();
    if (session.VideoSequences().Single(item => item.Id == seq) != changed)
        throw new Exception("Redo did not restore format");
    ulong folder = session.CreateFolder("素材");
    if (session.BinEntries().Single(e => e.Id == folder) is not { Folder: "素材", Parent: null })
        throw new Exception("Project folder identity");
    long position = EditHistory.Position;
    Expect<EditException>(() => session.SetSequenceProperties(changed with { Id = folder }));
    if (position != EditHistory.Position) throw new Exception("Error committed history");
    Expect<ArgumentOutOfRangeException>(() => session.SetSequenceProperties(changed with { FrameRate = default }));
    while (events.TryRead(out _)) { }
    events.Dispose();
    var path = Path.GetFullPath(fixture);
    ulong media = session.Import(path);
    if (events.TryRead(out _) || session.FootagePath(media) != path) throw new Exception("Footage or unsubscribe");
    var item = session.MediaItems().Single();
    if (FrameTime.Count(item.Length, item.Rate) != 3) throw new Exception("Missing MKV duration");
    if (item.Width != 64 || item.Height != 32 || item.Id != media) throw new Exception("Viewer media");
    var firstSource = session.RenderAsync(media, new(0, 1), 64, 32).GetAwaiter().GetResult();
    var scratch = new float[64 * 32 * 4];
    var direct = session.RenderIntoAsync(media, new(0, 1), 64, 32, scratch).GetAwaiter().GetResult();
    if (!direct.Pixels.Equals(new ReadOnlyMemory<float>(scratch)) || !scratch.AsSpan().SequenceEqual(firstSource.Pixels.Span))
        throw new Exception("Direct preview buffer mismatch");
    Expect<ArgumentException>(() => session.RenderIntoAsync(media, new(0, 1), 64, 32, new float[3]));
    Expect<OperationCanceledException>(() => session.RenderIntoAsync(media, new(0, 1), 64, 32, scratch, new(true)));
    var second = session.RenderAsync(media, new(1, 30), 64, 32).GetAwaiter().GetResult();
    Console.WriteLine($"Viewer samples {firstSource.Pixels.Span[0]} {second.Pixels.Span[0]} PQ={firstSource.IsPq}");
    if (!firstSource.IsPq || Math.Round(firstSource.Pixels.Span[0] * 1023) != 80 ||
        Math.Round(second.Pixels.Span[0] * 1023) != 104) throw new Exception("PQ source frame");
    var empty = session.RenderAsync(seq, new(0, 1), 64, 32).GetAwaiter().GetResult();
    if (empty.Pixels.Length != 8192) throw new Exception("Sequence render");
    Expect<OperationCanceledException>(() => session.RenderAsync(media, new(0, 1), 64, 32, new(true)));
    Expect<ArgumentOutOfRangeException>(() => session.RenderAsync(media, new(0, 1), int.MaxValue, int.MaxValue));
    var clipSequence = session.CreateSequence("对照", 64, 32, new(30, 1));
    session.PlaceVideo(media, 0, 0, 3);
    var track = session.Tracks(clipSequence).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
    var placed = track.Blocks.Single();
    if (placed.Start.Numerator != 0 || FrameTime.Count(placed.End, new(30, 1)) != 3)
        throw new Exception($"Wrong timeline range {placed}");
    EditHistory.Undo();
    if (session.Tracks(clipSequence).Any(t => t.Blocks.Count > 0)) throw new Exception("Ghost clip");
    EditHistory.Redo();
    var render = session.RenderAsync(clipSequence, new(1, 30), 64, 32);
    if (session.CaptureOve().Length == 0) throw new Exception("Snapshot during render");
    var cut = render.GetAwaiter().GetResult();
    if (Math.Round(cut.Pixels.Span[0] * 1023) != 104)
        throw new Exception($"Timeline frame value {cut.Pixels.Span[0]}");
    var project = Path.Combine(work.FullName, "测试.ove");
    session.Save(project);
    var shutdown = session.Subscribe();
    session.Dispose();
    shutdown.Dispose();
    EditHistory.Clear();
    using var opened = EditorSession.Open(project);
    var saved = opened.VideoSequences().Single(item => item.Name == "成片");
    if (saved != (changed with { Id = saved.Id })) throw new Exception("Saved sequence");
    Console.WriteLine("PASS: import, edit callback, cancellation, single-step undo/redo, persistence");
}
finally
{
    EditHistory.Clear();
    work.Delete(true);
}

unsafe
{
    var dirCopy = Directory.CreateTempSubdirectory("oak-library-");
    try
    {
        var path = Path.Combine(dirCopy.FullName, "剪辑 库.db");
        if (EditorSession.IsLibrary(path) || File.Exists(path)) throw new Exception("Probe created a database");
        Expect<InvalidDataException>(() => EditorSession.OpenLibraryProject(path, "missing").Dispose());
        if (File.Exists(path)) throw new Exception("Open created a database");
        File.WriteAllText(path, "invalid");
        if (EditorSession.IsLibrary(path) || File.ReadAllText(path) != "invalid")
            throw new Exception("Wrong schema accepted or modified");
        File.Delete(path);
        Expect<FileNotFoundException>(() => LibrarySnapshot.CreateAsync(path).GetAwaiter().GetResult());
        Expect<OperationCanceledException>(() => LibrarySnapshot.CreateAsync(path, new(true)).GetAwaiter().GetResult());
        // A failed source read must not publish an empty library or try a
        // different destination. Simulate an inaccessible WAL sidecar.
        var inaccessible = path + ".blocked";
        using (new WalFixture(inaccessible)) { }
        Directory.CreateDirectory(inaccessible + "-wal");
        var unused = path + ".unused";
        try
        {
            LibrarySnapshot.CreateCopy(inaccessible, default, null,
                () => dirCopy.CreateSubdirectory("failed-source"), unused);
            throw new Exception("Inaccessible WAL accepted");
        }
        catch (IOException error) when (error.Message.Contains(inaccessible, StringComparison.Ordinal)) { }
        if (Directory.Exists(unused) || Directory.Exists(Path.Combine(dirCopy.FullName, "failed-source")))
            throw new Exception("Source error leaked a snapshot or retried in cache");
        using var reader = new WalFixture(path);
        var uri = EditorSession.LibraryUri(path);
        byte[] uuid = new byte[128];
        var name = "测试 🎬"u8;
        int length;
        fixed (byte* root = uri, title = name, id = uuid)
        {
            length = Native.storage_library_create(root, (nuint)uri.Length, title, (nuint)name.Length, id, (nuint)uuid.Length);
            if (length <= 0 || length >= uuid.Length || Native.storage_library_count(root, (nuint)uri.Length) != 1)
                throw new Exception($"Library creation failed ({length})");
        }
        var key = System.Text.Encoding.UTF8.GetString(uuid, 0, length);
        byte[] main = File.ReadAllBytes(path);
        byte[] wal = File.ReadAllBytes(path + "-wal");
        if (wal.Length == 0) throw new Exception("No live WAL");
        // Simulate a temp location that accepts the database but refuses the
        // rollback journal. The fallback must still include the live WAL row.
        var blocked = dirCopy.CreateSubdirectory("blocked");
        blocked.CreateSubdirectory("library.db-journal");
        var cache = dirCopy.CreateSubdirectory("cache");
        var fallback = LibrarySnapshot.CreateCopy(path, default, null, () => blocked, cache.FullName);
        try
        {
            if (Directory.Exists(blocked.FullName) || fallback.Parent?.FullName != cache.FullName)
                throw new Exception("Failed snapshot was not relocated");
            var recovered = Path.Combine(fallback.FullName, "library.db");
            try
            {
                if (EditorSession.ListLibraryRows(recovered, default).Single().Entry.Uuid != key)
                    throw new Exception("Relocated snapshot missed WAL data");
            }
            finally { EditorSession.CloseLibraryCopy(recovered); }
        }
        finally { fallback.Delete(true); }
        using (var snapshot = LibrarySnapshot.CreateAsync(path).GetAwaiter().GetResult())
        {
            if (snapshot.Projects.Single() != new LibraryEntry(key, "测试 🎬")) throw new Exception("WAL entry");
            Expect<OperationCanceledException>(() => snapshot.ReadProject(0, new(true)));
            using var restored = EditorSession.RestoreOve(snapshot.ReadProject(0));
            restored.CreateSequence("副本独有");
            if (restored.Filename.Length != 0 || restored.VideoSequences().Single().Name != "副本独有")
                throw new Exception("Copy was not detached");
        }
        if (OperatingSystem.IsLinux() && Directory.EnumerateFiles("/proc/self/fd").Any(fd =>
            new FileInfo(fd).LinkTarget?.Contains("oak-library-copy-", StringComparison.Ordinal) == true))
            throw new Exception("Temporary database remains open");
        if (!main.AsSpan().SequenceEqual(File.ReadAllBytes(path)) ||
            !wal.AsSpan().SequenceEqual(File.ReadAllBytes(path + "-wal")))
            throw new Exception("Library backup changed the source");
        // Force multiple SQLite page batches and a second JSON read after the initial 64 KiB.
        string longName = new string('界', 450000);
        byte[] longBytes = System.Text.Encoding.UTF8.GetBytes(longName);
        fixed (byte* root = uri, title = longBytes, id = uuid)
            if (Native.storage_library_create(root, (nuint)uri.Length, title, (nuint)longBytes.Length,
                id, (nuint)uuid.Length) <= 0) throw new Exception("Large library fixture");
        using var cancellation = new CancellationTokenSource();
        var progress = new CancelAfterBatch(cancellation);
        var previous = Directory.GetDirectories(Path.GetTempPath(), "oak-library-copy-*");
        Expect<OperationCanceledException>(() => LibrarySnapshot.CreateAsync(path, cancellation.Token, progress)
            .GetAwaiter().GetResult());
        if (progress.Remaining <= 0 || Directory.GetDirectories(Path.GetTempPath(), "oak-library-copy-*").Except(previous).Any())
            throw new Exception("Cancelled backup did not release its private copy");
        using (var retry = LibrarySnapshot.CreateAsync(path).GetAwaiter().GetResult())
            if (retry.Projects.Count != 2 || !retry.Projects.Any(row => row.Name == longName))
                throw new Exception("Large listing after cancellation");
        Console.WriteLine("PASS: consistent WAL copy, mid-backup cancellation, cleanup, large listing retry");
        if (!EditorSession.IsLibrary(path)) throw new Exception("Valid library rejected");
        Expect<ArgumentException>(() => EditorSession.OpenLibraryProject(path, key + "&project=other").Dispose());
        Expect<InvalidDataException>(() => EditorSession.OpenLibraryProject(path, "missing").Dispose());
        using var loaded = EditorSession.OpenLibraryProject(path, key);
        if (loaded.VersionInfo != 0) throw new Exception("Library project version");
        Expect<ArgumentException>(() => EditorSession.CreateLibraryEntry(path, " "));
        Expect<ArgumentException>(() => EditorSession.CreateLibraryEntry(path, "bad\0name"));
        Expect<ArgumentException>(() => EditorSession.DuplicateLibraryEntry(path, "?project=other"));
        Expect<IOException>(() => EditorSession.DuplicateLibraryEntry(path, "missing"));
        Expect<ArgumentException>(() => EditorSession.ImportLibraryEntry(path, "other.otio"));
        Expect<FileNotFoundException>(() => EditorSession.ImportLibraryEntry(path, "missing.ove"));
        Expect<ArgumentException>(() => EditorSession.CopyToLibrary(path, [], "bad\0name"));
        Expect<InvalidDataException>(() => EditorSession.CopyToLibrary(path, [], "bad source"));
        var absent = path + ".missing";
        Expect<InvalidDataException>(() => EditorSession.CreateLibraryEntry(absent, "New"));
        if (File.Exists(absent)) throw new Exception("Library write created missing database");
        Expect<ArgumentException>(() => EditorSession.RenameLibraryEntry(path, new(key, "测试 🎬"), " "));
        Expect<ArgumentException>(() => EditorSession.RenameLibraryEntry(path, new(key, "测试 🎬"), "a\0b"));
        Expect<ArgumentException>(() => EditorSession.DeleteLibraryEntry(path, new("wrong", "")));
        Expect<IOException>(() => EditorSession.DeleteLibraryEntry(path, new(Guid.NewGuid().ToString(), "")));
        Expect<InvalidDataException>(() => EditorSession.RenameLibraryEntry(absent, new(key, ""), "missing"));
        Expect<IOException>(() => EditorSession.ExportLibraryEntry(path, key, "bad.mp4"));
        Expect<IOException>(() => EditorSession.DeleteLibraryEntry(path, new(key, "测试 🎬"), () => throw new IOException()));
        Expect<IOException>(() => EditorSession.RenameLibraryEntry(path, new(key, "stale"), "Wrong"));
        Expect<IOException>(() => EditorSession.DeleteLibraryEntry(path, new(key, "stale")));
        var createdId = EditorSession.CreateLibraryEntry(path, "新建");
        var duplicateId = EditorSession.DuplicateLibraryEntry(path, key);
        using var unsaved = EditorSession.Create();
        unsaved.CreateSequence("未保存序列");
        string unsavedName = unsaved.ProjectName;
        long atCopy = EditHistory.Position;
        using (var target = new LibraryTarget(path))
        {
            var expected = target.Identity;
            LibraryTarget.VerifyExpected(path, expected);
            // Simulate A being replaced by a valid B during OVE staging.
            string replacement = target.BackupAsync(dirCopy.FullName).GetAwaiter().GetResult();
            using (var header = File.OpenRead(replacement))
            {
                header.Position = 18;
                if (header.ReadByte() != 1 || header.ReadByte() != 1)
                    throw new Exception("Backup still requires WAL");
            }
            Expect<IOException>(() => EditorSession.CopyToLibrary(replacement, unsaved.CaptureOve(), "Wrong library",
                () => LibraryTarget.VerifyExpected(replacement, expected)));
            using var unchanged = LibrarySnapshot.CreateAsync(replacement).GetAwaiter().GetResult();
            if (unchanged.Projects.Count != 4) throw new Exception("Wrong library changed");
        }
        var inserted = EditorSession.CopyToLibrary(path, unsaved.CaptureOve(), "新副本 🎬");
        if (unsaved.ProjectName != unsavedName || unsaved.Filename.Length != 0 || EditHistory.Position != atCopy)
            throw new Exception("Library save modified original document");
        using (var fresh = LibrarySnapshot.CreateAsync(path).GetAwaiter().GetResult())
        {
            var rows = fresh.Projects.ToDictionary(e => e.Uuid, e => e.Name);
            if (rows.Count != 5 || rows[key] != "测试 🎬" || rows[duplicateId] != "测试 🎬 (copy)" ||
                rows[createdId] != "新建" || rows[inserted] != "新副本 🎬")
                throw new Exception("Library row identity or naming mismatch: " + rows[inserted]);
            using var reopenedCopy = EditorSession.RestoreOve(fresh.ReadProject(fresh.Projects.ToList().FindIndex(e => e.Uuid == inserted)));
            if (reopenedCopy.VideoSequences().Single().Name != "未保存序列") throw new Exception("Library lost sequence");
        }
        Console.WriteLine("PASS: explicit SQLite library, Unicode path, invalid schema and missing row");
        // Exercise the actual revision guard in-process too. IPC tests also
        // cover launching a fresh writer, whose branches are invisible here.
        Expect<InvalidDataException>(() => EditorSession.ReadLibraryRevision(absent, inserted));
        Expect<IOException>(() => EditorSession.ReadLibraryRevision(path, "missing"));
        Expect<IOException>(() => EditorSession.ReadLibraryDetails(path, "missing"));
        Expect<InvalidDataException>(() => EditorSession.ReadLibraryDetails(absent, inserted));
        var token = EditorSession.ReadLibraryRevision(path, inserted);
        var info = EditorSession.ReadLibraryDetails(path, inserted);
        if (info is not { Tracks: 4, Clips: 0, Footage: 0, DurationMilliseconds: 0, ModifiedSeconds: > 0 })
            throw new Exception($"Wrong library metadata {info}");
        using var edit = EditorSession.OpenLibraryProject(path, inserted);
        edit.CreateSequence("Second");
        foreach (var invalid in new[] { token with { Row = 0 }, token with { Sequence = -1 }, token with { Uuid = "not a UUID" } })
            Expect<ArgumentException>(() => edit.CommitLibrary(path, invalid, () => { }));
        Expect<InvalidDataException>(() => edit.CommitLibrary(absent, token, () => { }));
        Expect<IOException>(() => edit.CommitLibrary(path, token, () => throw new IOException()));
        EditorSession.ConfigureSnapshotInterval(0);
        var committed = edit.CommitLibrary(path, token, () => { });
        if (committed <= token.Sequence || EditorSession.ReadLibraryRevision(path, inserted) != (token with { Sequence = committed }))
            throw new Exception("Invalid commit revision");
        Expect<IOException>(() => edit.CommitLibrary(path, token, () => { }));
        if (WalFixture.LatestSnapshot(path, token.Row) != committed)
            throw new Exception("Zero interval did not snapshot the changed save");
        EditorSession.ConfigureSnapshotInterval(86400);
        edit.CreateSequence("Third");
        var nextCommit = edit.CommitLibrary(path, token with { Sequence = committed }, () => { });
        if (nextCommit <= committed || WalFixture.LatestSnapshot(path, token.Row) != committed)
            throw new Exception("Interval did not suppress a premature snapshot");
        EditorSession.ConfigureSnapshotInterval(600);
        var leaseRevision = token with { Sequence = nextCommit };
        var writer = Guid.NewGuid();
        var otherWriter = Guid.NewGuid();
        // Attempt a writer lease operation for the fixture session.
        BusyWriter? Claim(Guid id, string owner, WriterOperation op) =>
            EditorSession.WriterLease(path, leaseRevision, id, owner, op);
        Expect<ArgumentException>(() => Claim(Guid.Empty, "A", WriterOperation.Acquire));
        Expect<ArgumentException>(() => Claim(writer, "", WriterOperation.Acquire));
        Expect<ArgumentException>(() => Claim(writer, "a\nb", WriterOperation.Acquire));
        Expect<ArgumentException>(() => Claim(writer, new string('界', 100), WriterOperation.Acquire));
        Expect<InvalidDataException>(() => EditorSession.WriterLease(absent, leaseRevision, writer, "A", WriterOperation.Acquire));
        if (Claim(writer, "甲 🎬", WriterOperation.Acquire) != null ||
            Claim(otherWriter, "乙", WriterOperation.Acquire) is not { Owner: "甲 🎬", SecondsLeft: > 0 and <= 90 })
            throw new Exception("Lease owner unavailable");
        Expect<IOException>(() => Claim(otherWriter, "乙", WriterOperation.Release));
        Expect<IOException>(() => edit.CommitLibrary(path, leaseRevision, () => { }));
        Expect<ArgumentException>(() => edit.CommitLeased(path, leaseRevision, () => { }, Guid.Empty));
        Expect<IOException>(() => edit.CommitLeased(path, leaseRevision, () => { }, otherWriter));
        Claim(writer, "甲", WriterOperation.Renew);
        edit.CreateSequence("Fourth");
        long latest = edit.CommitLeased(path, leaseRevision, () => { }, writer);
        if (latest <= nextCommit) throw new Exception("Leased save did not advance revision");
        Claim(writer, "甲", WriterOperation.Release);
        Expect<IOException>(() => edit.CommitLeased(path, leaseRevision with { Sequence = latest }, () => { }, writer));
        Console.WriteLine("LIBRARY_WRITE_OK");
    }
    finally { dirCopy.Delete(true); }
}

var snapshots = Directory.CreateTempSubdirectory("oak-recovery-");
try
{
    var original = Path.Combine(snapshots.FullName, "原始.ove");
    using var editor = EditorSession.Create();
    var seq = editor.CreateSequence("序列");
    editor.SelectSequence(seq);
    editor.Save(original);
    var initialBytes = File.ReadAllBytes(original);
    editor.AddMarker(new Rational(3, 1), "章节一");
    bool wasModified = editor.IsModified;
    var bytes = editor.CaptureOve();
    if (editor.Filename != original || editor.IsModified != wasModified || bytes[^1] == 0 ||
        !File.ReadAllBytes(original).AsSpan().SequenceEqual(initialBytes))
        throw new Exception("Snapshot changed the original");
    editor.Dispose();
    using var restored = EditorSession.RestoreOve(bytes);
    if (restored.MarkerNames().Single() != "章节一" || restored.Filename.Length != 0)
        throw new Exception("Recovery lost the marker or retained the source path");
    Expect<InvalidDataException>(() => EditorSession.RestoreOve([]).Dispose());
    Expect<InvalidDataException>(() => EditorSession.RestoreOve("invalid"u8).Dispose());
    Console.WriteLine("PASS: session snapshot retains markers and leaves original untouched");
}
finally
{
    EditHistory.Clear();
    snapshots.Delete(true);
}

var recovery = Directory.CreateTempSubdirectory("oak-journal-");
try
{
    string copy = Path.Combine(recovery.FullName, "副本.ove");
    string checkpointDir = Path.Combine(recovery.FullName, "checkpoints");
    var timer = new TestTime();
    using var editor = EditorSession.Create();
    using var journal = new RecoveryJournal(editor, checkpointDir, TimeSpan.FromMinutes(1), timer);
    editor.CreateSequence("初稿");
    if (journal.Tick()) throw new Exception("Premature autosave");
    timer.Advance();
    if (RecoveryJournal.Find(checkpointDir).Any()) throw new Exception("Unexpected checkpoint");
    File.WriteAllText(checkpointDir, "blocked");
    Expect<IOException>(() => RecoveryJournal.Find(checkpointDir).ToArray());
    Expect<IOException>(() => journal.Tick());
    File.Delete(checkpointDir);
    if (!journal.Tick()) throw new Exception("Did not retry failed checkpoint");
    timer.Advance();
    if (journal.Tick()) throw new Exception("Unchanged project rewritten");
    editor.AddMarker(new Rational(1, 1), "恢复点");
    if (!journal.Tick()) throw new Exception("Missed marker");
    Expect<ArgumentException>(() => journal.SaveCopy(copy + ".txt"));
    journal.SaveCopy(copy);
    byte[] saved = File.ReadAllBytes(copy);
    editor.AddMarker(new Rational(2, 1), "副本之后");
    Expect<IOException>(() => journal.SaveCopy(copy));
    if (!saved.AsSpan().SequenceEqual(File.ReadAllBytes(copy)) ||
        Directory.EnumerateFiles(recovery.FullName, "*.tmp").Any())
        throw new Exception("Save copy clobbered an existing file or left staging data");
    journal.Dispose();
    editor.Dispose();
    EditHistory.Clear();
    Guid id = RecoveryJournal.Find(checkpointDir).Single();
    using var fromDisk = RecoveryJournal.Recover(checkpointDir, id);
    if (id != journal.Id || fromDisk.MarkerNames().Single() != "恢复点" || fromDisk.Filename != "")
        throw new Exception("Interrupted project recovery");
    using var next = new RecoveryJournal(fromDisk, checkpointDir, TimeSpan.FromMinutes(1), timer);
    timer.Advance();
    if (!next.Tick()) throw new Exception("Missing new checkpoint");
    string checkpoint = Path.Combine(checkpointDir, $"oak-recovery-{next.Id:N}.ove");
    File.Delete(checkpoint);
    Directory.CreateDirectory(checkpoint);
    Expect<UnauthorizedAccessException>(() => next.Close(discard: true));
    Directory.Delete(checkpoint);
    fromDisk.CreateSequence("错误后继续");
    timer.Advance();
    if (!next.Tick()) throw new Exception("Lost subscription after failed close");
    next.Close(discard: true);
    if (RecoveryJournal.Find(checkpointDir).Single() != id) throw new Exception("Discard touched another session");
    Console.WriteLine("PASS: autosave cadence, retry, no-clobber copies, recovery and isolated discard");
}
finally
{
    EditHistory.Clear();
    recovery.Delete(true);
}

// Build a legacy fixture whose only sequence has no parent folder.
using (var source = EditorSession.Create())
{
    source.CreateSequence("旧序列");
    var xml = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(source.CaptureOve()));
    var membership = xml.Descendants("children").SelectMany(c => c.Elements("child")).Single();
    membership.Remove();
    using var legacy = EditorSession.RestoreOve(System.Text.Encoding.UTF8.GetBytes(xml.ToString(System.Xml.Linq.SaveOptions.DisableFormatting)));
    if (legacy.VideoSequences().Single().Name != "旧序列") throw new Exception("Hidden legacy sequence");
    Console.WriteLine("PASS: unmounted legacy sequence");
}

var profile = Directory.CreateTempSubdirectory("oak-document-");
try
{
    string root = profile.FullName;
    var format = new Sequence(0, "初始", 1920, 1080, new Rational(25, 1));
    using (var doc = new ProjectDocument(EditorSession.Create(), root))
    {
        Expect<InvalidOperationException>(() => new ProjectDocument(EditorSession.Create(), root));
        ulong id = doc.Create(format);
        doc.Apply(format with { Id = id, Width = 1280 });
        doc.Undo();
        if (doc.Sequences.Single().Width != 1920) throw new Exception("Document undo");
        doc.Redo();
        doc.Import(Path.GetFullPath(fixture));
        doc.Undo();
        if (doc.Media.Count != 0) throw new Exception("Detached footage still visible");
        doc.Redo();
        if (!doc.Media.Contains(Path.GetFullPath(fixture)) || !doc.Flush() || doc.Flush())
            throw new Exception("Document checkpoint");
        Expect<InvalidOperationException>(doc.Save);
        var placement = doc.Sequences.Single();
        var dropLane = doc.Tracks(id).First(t => t.Media == TrackMedia.Video).Id;
        var sourceItem = doc.Sources.Single();
        long revision = doc.Revision;
        var proposal = new EditProposal(placement, TrackMedia.Video, 99, null, null, 0);
        Expect<InvalidOperationException>(() => doc.ApplyProposal(proposal, revision - 1));
        Expect<InvalidOperationException>(() => doc.ApplyProposal(proposal with { Sequence = placement with { Id = 0 } }, revision));
        Expect<InvalidOperationException>(() => doc.ApplyProposal(proposal, revision));
        Expect<InvalidOperationException>(() => doc.ApplyProposal(proposal with { Track = dropLane, Clip = 1 }, revision));
        Expect<InvalidOperationException>(() => doc.ExecuteExtensionEdit(proposal));
        Expect<ArgumentException>(() => doc.AssistantRead("not-a-tool"));
        Expect<ArgumentOutOfRangeException>(() => doc.PlaceMedia(placement, dropLane, 0, []));
        Expect<ArgumentOutOfRangeException>(() => doc.PlaceMedia(placement, dropLane, -1, [(sourceItem, 0, 1)]));
        foreach (var invalid in new[] { sourceItem with { Id = ulong.MaxValue }, sourceItem with { Path = "relinked" } })
        {
            Expect<InvalidOperationException>(() => doc.PlaceMedia(placement, dropLane, 0, [(sourceItem, 0, 1), (invalid, 0, 1)]));
            Expect<InvalidOperationException>(() => doc.EditSource(placement, invalid, dropLane, null, 0, 1, 0, false));
        }
        foreach (var (offset, length) in new[] { (0L, 0L), (-1L, 1L), (0L, long.MaxValue) })
            Expect<InvalidOperationException>(() => doc.PlaceMedia(placement, dropLane, 0, [(sourceItem, offset, length)]));
        Expect<OverflowException>(() => doc.PlaceMedia(placement, dropLane, long.MaxValue, [(sourceItem, 0, 1)]));
        Expect<OverflowException>(() => doc.EditSource(placement, sourceItem, dropLane, null, 0, 1, long.MaxValue, true));
        Expect<InvalidOperationException>(() => doc.EditSource(placement, sourceItem, dropLane, null, 0, long.MaxValue, 0, true));
        if (doc.Revision != revision || doc.Length(id).Numerator != 0)
            throw new Exception("Rejected batch partially placed media");
        var initialSettings = doc.Settings;
        var invalidConfig = Path.Combine(root, "invalid.ocio");
        File.WriteAllText(invalidConfig, "invalid config");
        Expect<InvalidDataException>(() => doc.ApplySettings(initialSettings with { Config = invalidConfig }));
        if (doc.Settings != initialSettings) throw new Exception("Invalid OCIO changed project metadata");
        var delivery = new ProjectSettings("acescg", "bt2020", "pq", "", 2, root);
        doc.ApplySettings(delivery);
        if (doc.Settings != delivery || doc.CacheDirectory("unused") != Path.Combine(root, "oak"))
            throw new Exception($"Unexpected color or cache settings {doc.Settings}");
        var disconnected = new EditorPreferences(CacheRoot: Path.Combine(root, "offline"));
        if (doc.CacheDirectory(() => disconnected.CacheDirectory) != Path.Combine(root, "oak"))
            throw new Exception("Project cache did not override offline global path");
        string settingsFile = Path.Combine(root, "项目属性.ove");
        doc.SaveCopy(settingsFile);
        string savedSettings = File.ReadAllText(settingsFile);
        using (var check = EditorSession.RestoreOve(File.ReadAllBytes(settingsFile)))
            if (check.ReadSettings() != delivery || check.IsModified)
                throw new Exception($"Settings not restored {check.ReadSettings()}");
        foreach (string legacyWorking in new[] { "legacy", "srgb", "srgb_legacy" })
        {
            string legacy = savedSettings.Replace("acescg", legacyWorking)
                .Replace("bt2020", "p3").Replace(">pq<", ">st2084<");
            var expected = delivery with { Gamut = "displayp3" };
            // Inspect normalized project data after serialization.
            void VerifyNormalized(EditorSession check)
            {
                string xml = System.Text.Encoding.UTF8.GetString(check.CaptureOve());
                if (check.ReadSettings() != expected || check.IsModified ||
                    !xml.Contains(">acescg<") || xml.Contains($">{legacyWorking}<"))
                    throw new Exception($"Legacy settings not normalized {check.ReadSettings()}");
            }
            string legacyProjectFile = Path.Combine(root, $"{legacyWorking}.ove");
            File.WriteAllText(legacyProjectFile, legacy);
            using (var check = EditorSession.Open(legacyProjectFile))
                VerifyNormalized(check);
            if (File.ReadAllText(legacyProjectFile) != legacy) throw new Exception("Open changed legacy XML on disk");
            using (var check = EditorSession.RestoreOve(System.Text.Encoding.UTF8.GetBytes(legacy)))
                VerifyNormalized(check);
        }
        doc.ApplySettings(delivery with { CacheMode = 1, CachePath = "" });
        if (doc.CacheDirectory("unused") != Path.Combine(root, "oak"))
            throw new Exception("Project relative cache");
        doc.ApplySettings(initialSettings);
        if (doc.CacheDirectory("fallback") != "fallback")
            throw new Exception("Default cache");
        Console.WriteLine("PROJECT_SETTINGS_OK");
        string firstCopy = Path.Combine(root, "独立副本.ove");
        doc.SaveCopy(firstCopy);
        var old = File.ReadAllBytes(firstCopy);
        doc.Create(format with { Name = "保存修改" });
        doc.Save();
        var updated = File.ReadAllBytes(firstCopy);
        if (updated.AsSpan().SequenceEqual(old)) throw new Exception("Save failed");
        using (var reopened = EditorSession.RestoreOve(updated))
            if (!reopened.VideoSequences().Any(s => s.Name == "保存修改")) throw new Exception("Save did not persist");
        doc.Save();
        Expect<IOException>(() => doc.SaveCopy(firstCopy));
        if (doc.SavedPath != firstCopy) throw new Exception("Save target changed");
        string movedCopy = firstCopy + ".moved";
        File.Move(firstCopy, movedCopy);
        File.Copy(movedCopy, firstCopy);
        Expect<IOException>(doc.Save);
        File.Delete(firstCopy);
        File.Move(movedCopy, firstCopy);
        File.WriteAllBytes(firstCopy, old);
        Expect<IOException>(doc.Save);
        if (!File.ReadAllBytes(firstCopy).AsSpan().SequenceEqual(old)) throw new Exception("Clobbered external edit");
        File.Delete(firstCopy);
        Expect<IOException>(doc.Save);
        string secondCopy = Path.Combine(root, "改存.ove");
        doc.SaveCopy(secondCopy);
        doc.Save();
        if (doc.SavedPath != secondCopy || File.Exists(firstCopy) ||
            Directory.EnumerateFiles(root, ".oak-*").Any()) throw new Exception("Unexpected save destination or staging file");
        Expect<EditException>(() => doc.Apply(format with { Id = ulong.MaxValue }));
        if (!doc.Flush()) throw new Exception("Failed command left no checkpoint");
        doc.Create(format with { Name = "关闭前" });
    }
    Guid lastCheckpoint = RecoveryJournal.Find(root).Single();
    using (var recovered = new ProjectDocument(RecoveryJournal.Recover(root, lastCheckpoint), root))
    {
        if (EditHistory.CanUndo || !recovered.Sequences.Any(s => s.Name == "关闭前") ||
            !recovered.Media.Contains(Path.GetFullPath(fixture))) throw new Exception("Document recovery");
    }
    using (var clean = new ProjectDocument(EditorSession.Create(), root))
    {
        clean.Create(format);
        clean.Flush();
        clean.SaveCopy(Path.Combine(root, "干净.ove"));
        if (clean.Tick() || clean.Flush()) throw new Exception("Clean copy should not be checkpointed");
        using var stop = new CancellationTokenSource();
        var output = clean.Sequences[0].Id;
        var closing = Enumerable.Range(0, 8).Select(_ =>
            clean.RenderAsync(output, new(0, 1), 64, 32, stop.Token)).ToArray();
        var finalRender = clean.RenderAsync(output, new(0, 1), 64, 32, default);
        stop.Cancel();
        clean.Dispose();
        if (!finalRender.IsCompletedSuccessfully || closing.Any(t => !t.IsCompleted))
            throw new Exception("Native render still running at close");
    }
    if (RecoveryJournal.Find(root).Single() != lastCheckpoint) throw new Exception("Clean close isolation");
    Console.WriteLine("PASS: document boundary, media, error checkpoint, close and reopen");
}
finally { profile.Delete(true); }

sealed class CancelAfterBatch(CancellationTokenSource cancellation) : IProgress<int>
{
    public int Remaining { get; private set; }
    /// <summary>Cancel at the first progress notification.</summary>
    public void Report(int value) { Remaining = value; cancellation.Cancel(); }
}

sealed class TestTime : TimeProvider
{
    private long now;
    /// <summary>Return the deterministic test timestamp.</summary>
    public override long GetTimestamp() => now;
    /// <summary>Advance simulated time without sleeping.</summary>
    public void Advance() => now += TimestampFrequency * 60;
}
