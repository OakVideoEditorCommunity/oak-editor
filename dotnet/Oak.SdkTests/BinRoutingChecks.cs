using System.Text.Json.Nodes;
using System.Globalization;
using Oak.Application;
using Quercus;

internal static class BinRoutingChecks
{
    internal static void CheckBinTools(string path)
    {
        var root = Directory.CreateTempSubdirectory("oak-bin-test-");
        try
        {
            using var doc = new ProjectDocument(EditorSession.Create(), root.FullName);
            doc.Create(new Sequence(0, "Bin test", 64, 32, new Rational(30, 1)));
            doc.Import(path);
            var tools = new AutonomousTools(doc, doc.Sequences.Single(), false, false);
            var original = doc.Sources.Single().Id;
            var folder = tools.Call("bin_create_folder", new() { ["name"] = "Footage" })["id"]!.GetValue<string>();
            var items = tools.Call("bin_list", new())["items"]!.AsArray();
            if (items.Count != 3 || items.ToJsonString().Contains(Path.GetDirectoryName(path)!))
                throw new Exception("Unexpected bin listing");
            var ids = new JsonArray(original.ToString(CultureInfo.InvariantCulture));
            tools.Call("bin_move", new() { ["ids"] = ids, ["folder"] = folder });
            var args = new JsonObject { ["ids"] = new JsonArray(folder) };
            tools.Call("bin_copy", args);
            var copy = doc.Sources.Single(s => s.Id != original);
            foreach (var source in doc.Sources)
                tools.Call("clip_place_linked", new() { ["footage"] = source.Id.ToString(CultureInfo.InvariantCulture),
                    ["start"] = source.Id == original ? 0 : .5, ["end"] = source.Id == original ? .5 : 1 });
            var scope = tools.Call("bin_remove_preview", args);
            if (scope["clips"]!.GetValue<int>() != 2 || doc.Sources.Count != 2)
                throw new Exception("Unexpected scope for preview");
            tools.Call("bin_remove", args);
            if (doc.Sources.Single().Id != copy.Id || !File.Exists(path)) throw new Exception("Lost other copy");
            tools.Call("undo", new());
            if (doc.Sources.Count != 2) throw new Exception("Agent removal undo failed");
            Console.WriteLine("Agent bin tools passed");
        }
        finally { root.Delete(true); }
    }

    internal static void CheckRecursiveRemoval(string path)
    {
        using var session = EditorSession.Create();
        var folder = session.AddFolder("A", null);
        var child = session.AddFolder("sub", folder);
        var empty = session.AddFolder("B", null);
        ulong first = session.Import(path), second = session.Import(path);
        if (first == second) throw new Exception("Duplicate imports shared an ID");
        session.EditBin([first], child, false);
        var seq = session.CreateSequence("Test", 128, 72, new(30, 1));
        session.PlaceLinked(first, 0, 30);
        session.PlaceLinked(second, 30, 60);
        ulong[] Clips() => session.Tracks(seq).SelectMany(t => t.Blocks).Where(b => b.IsClip)
            .Select(b => b.Id).Order().ToArray();
        var original = Clips();
        var kept = session.Tracks(seq).SelectMany(t => t.Blocks).Where(b => b.IsClip && b.FootageId == second)
            .Select(b => b.Id).Order().ToArray();
        if (kept.Length != 2 || original.Length != 4) throw new Exception("Missing linked clips");
        foreach (ulong[] roots in new ulong[][] { [first], [folder, child, empty] })
        {
            var plan = session.BinRemoval(roots);
            if (plan.ClipCount != 2 || plan.ItemNames.Length != (roots.Length == 1 ? 1 : 4))
                throw new Exception("Unexpected removal scope");
            session.RemoveFromBin(roots, plan);
            void Verify()
            {
                if (!Clips().SequenceEqual(kept) || session.MediaItems().Single().Id != second ||
                    !File.Exists(path) || session.BinEntries().Any(b => roots.Contains(b.Id)))
                    throw new Exception("Removal affected the wrong references");
            }
            Verify();
            EditHistory.Undo();
            if (!Clips().SequenceEqual(original) || session.BinEntries().Single(b => b.Id == first).Parent != child)
                throw new Exception("Incomplete undo");
            EditHistory.Redo();
            Verify();
            EditHistory.Undo();
        }
        var inside = session.CreateSequence("Contained", 128, 72, new(30, 1));
        session.PlaceLinked(second, 0, 30);
        session.EditBin([inside], child, false);
        session.RemoveFromBin([folder], session.BinRemoval([folder]));
        if (!Clips().SequenceEqual(kept) || session.VideoSequences().Any(s => s.Id == inside))
            throw new Exception("Unexpected sequence removal");
        session.RemoveFromBin([second], session.BinRemoval([second]));
        EditHistory.Undo();
        EditHistory.Undo();
        if (session.Tracks(inside).SelectMany(t => t.Blocks).Count(b => b.IsClip) != 2)
            throw new Exception("Lost contained clips");
        EditHistory.Clear();
        Console.WriteLine("Recursive bin removal passed");
    }

    /// <summary>Verify project bin operations and source routing.</summary>
    internal static void Run(string mono, string stereo, string output)
    {
        CheckGrading(Path.GetDirectoryName(mono)!, false);
        CheckGrading(Path.GetDirectoryName(mono)!, true);
        CheckLight(Path.GetDirectoryName(mono)!);
        CameraChecks.CheckMoves(Path.GetDirectoryName(mono)!);
        using var session = EditorSession.Create();
        ulong a = session.Import(mono), b = session.Import(stereo);
        try { session.EditBin([ulong.MaxValue], null, false); throw new Exception("Unknown entry"); }
        catch (ArgumentException) { }
        var folder = session.AddFolder("Audio", null);
        var child = session.AddFolder("Take 1", folder);
        session.EditBin([a,b], child, false);
        if (session.BinEntries().Count(e => e.Parent == child) != 2) throw new Exception("Folder membership");
        try { session.EditBin([folder], child, false); throw new Exception("Folder cycle"); }
        catch (EditException) { }
        try { session.EditBin([a,folder], null, true); throw new Exception("Removed nonempty folder"); }
        catch (EditException) { }
        if (!session.BinEntries().Any(e => e.Id == a)) throw new Exception("Partial bin removal");
        session.EditBin([a,b], null, true);
        if (session.MediaItems().Count != 0 || !File.Exists(mono) || !File.Exists(stereo))
            throw new Exception("Project-only removal");
        EditHistory.Undo();
        var seq = session.CreateSequence("Mix", 128, 72, new(30, 1));
        ulong clip = session.PlaceAudio(a, 0, 0, 30);
        session.DeleteClips(seq, [clip]);
        if (session.Tracks(seq).SelectMany(t => t.Blocks).Any(c => c.IsClip) || session.SequenceLength(seq).Numerator != 0)
            throw new Exception("Final clip did not leave a zero-length sequence");
        EditHistory.Undo();
        try { session.EditBin([a], null, true); throw new Exception("Removed used media"); }
        catch (EditException) { }
        if (session.AudioRouting(a).Inputs != 1 || session.AudioRouting(b).Inputs != 2) throw new Exception("Channel probe");
        session.SetAudioRouting(a, new(1, 2, [1, 1], false));
        // Check the expected bin state.
        void Check(ulong id, double ratio)
        {
            var pcm = session.MixAsync(id, 0, 4800).GetAwaiter().GetResult();
            if (pcm.Max() < .02) throw new Exception("Missing signal");
            for (int i=0;i<pcm.Length;i+=2)
                if (Math.Abs(pcm[i+1]-pcm[i]*ratio) > .0002) throw new Exception($"Routing {id} {pcm[i]} {pcm[i+1]}");
        }
        Check(a, 1);
        Check(seq, 1);
        session.SetAudioRouting(a, new(1, 2, [1, -.5], false));
        Check(seq, -.5);
        EditHistory.Undo();
        Check(seq, 1);
        EditHistory.Redo();
        Check(seq, -.5);
        session.SetAudioRouting(b, new(2, 2, [0, 1, 0, 1], false));
        Check(b, 1);
        session.ExportAsync(seq, output, ExportPreset.Wave, false).GetAwaiter().GetResult();
        var saved = session.CaptureOve();
        // Only the sixth channel has signal. A premature stereo downmix would lose it.
        ulong surround = session.Import(Path.Combine(Path.GetDirectoryName(mono)!, "surround.wav"));
        if (session.AudioRouting(surround).Inputs != 6) throw new Exception("Surround channel count");
        session.SetAudioRouting(surround, new(6, 2, [0,0,0,0,0,1, 0,0,0,0,0,-.25], false));
        Check(surround, -.25);
        session.SetAudioRouting(surround, session.AudioRouting(surround) with { Automatic = true });
        if (!session.AudioRouting(surround).Automatic) throw new Exception("Reset routing");
        ulong picture = session.Import(Path.Combine(Path.GetDirectoryName(mono)!, "av-bin.mkv"));
        var videoSeq = session.CreateSequence("Video", 128, 72, new(30, 1));
        ulong single = session.PlaceVideo(picture, 0, 0, 30);
        session.DeleteClips(videoSeq, [single]);
        if (session.SequenceLength(videoSeq).Numerator != 0) throw new Exception("Last video clip");
        session.PlaceLinked(picture, 0, 30);
        var linked = session.Tracks(videoSeq).SelectMany(t => t.Blocks).Where(t => t.IsClip).ToArray();
        if (linked.Length != 2) throw new Exception("Expected a linked pair");
        session.DeleteClips(videoSeq, [linked[0].Id]);
        if (session.SequenceLength(videoSeq).Numerator != 0) throw new Exception("Last linked pair");
        EditHistory.Undo();
        var plan = session.BinRemoval([picture]);
        if (plan.ClipCount != 2 || plan.SequenceNames.Single() != "Video") throw new Exception("Linked deletion plan");
        var video = session.Tracks(videoSeq).First(t => t.Media == TrackMedia.Video);
        session.SetTrack(video.Id, TrackSwitch.Locked, true);
        if (!session.BinRemoval([picture]).Locked) throw new Exception("Locked clip");
        try { session.RemoveFromBin([picture], plan); throw new Exception("Removed locked clip"); }
        catch (InvalidOperationException) { }
        session.SetTrack(video.Id, TrackSwitch.Locked, false);
        var second = session.CreateSequence("Other", 128, 72, new(30, 1));
        var spare = session.PlaceVideo(picture, 0, 0, 30);
        var light = session.InsertEffect(session.Graph(second, spare), "org.olivevideoeditor.Olive.basiclight");
        var controls = session.Parameters(session.Graph(second, spare), light).Where(p => p.Kind == ParameterKind.Float).ToArray();
        if (controls.Length != 7 || controls.Any(p => p.Minimum![0] >= 0 || p.Maximum![0] <= 0)) throw new Exception("Basic light controls");
        session.SetParameter(session.Graph(second, spare), light, "contrast_in", -1, "-20");
        var grade = session.InsertEffect(session.Graph(second, spare), "org.olivevideoeditor.Olive.grade");
        session.SetParameter(session.Graph(second, spare), grade, "whitepoint_in", -1, "12");
        try { session.SetParameter(session.Graph(second, spare), grade, "blackpoint_in", -1, "258373"); throw new Exception("Point range"); }
        catch (ArgumentOutOfRangeException) { }
        try { session.RemoveFromBin([picture], plan); throw new Exception("Stale confirmation"); }
        catch (InvalidOperationException) { }
        plan = session.BinRemoval([picture]);
        if (plan.ClipCount != 3 || plan.SequenceNames.Length != 2) throw new Exception("Missing clip references");
        session.RemoveFromBin([picture], plan);
        if (session.MediaItems().Any(m => m.Id == picture) || session.SequenceLength(videoSeq).Numerator != 0 ||
            session.SequenceLength(second).Numerator != 0 || !File.Exists(Path.Combine(Path.GetDirectoryName(mono)!, "av-bin.mkv")))
            throw new Exception("Incomplete removal");
        EditHistory.Undo();
        if (session.BinRemoval([picture]).ClipCount != 3) throw new Exception("Removal undo");
        var target = session.CreateSequence("Nested", 128, 72, new(30, 1));
        var lane = session.Tracks(target).First(t => t.Media == TrackMedia.Video);
        session.PlaceSequence(target, videoSeq, lane.Id, 3, 30);
        if (Oak.Application.FrameTime.Count(session.SequenceLength(target), new Rational(30, 1)) != 33) throw new Exception($"Nested sequence placement {session.SequenceLength(target)}");
        try { session.EditBin([videoSeq], null, true); throw new Exception("Nested sequence removed"); }
        catch (EditException) { }
        EditHistory.Undo();
        if (session.SequenceLength(target).Numerator != 0) throw new Exception("Nested sequence undo");
        EditHistory.Clear();
        MediaPlacementChecks.Run(mono, Path.Combine(Path.GetDirectoryName(mono)!, "av-bin.mkv"));
        using var reopened = EditorSession.RestoreOve(saved);
        var src = reopened.MediaItems().Single(f => f.Path == Path.GetFullPath(mono));
        if (reopened.AudioRouting(src.Id).Gains[1] != -.5 ||
            reopened.BinEntries().Single(e=>e.Id==src.Id).Parent == null) throw new Exception("Bin/routing round-trip");
        using var batch = EditorSession.Create();
        using var doc = new Oak.Application.ProjectDocument(batch, Path.GetDirectoryName(mono)!);
        var bin = batch.AddFolder("Imports", null);
        var scene = batch.CreateSequence("Drop", 128, 72, new(30, 1));
        var laneId = batch.Tracks(scene).First(t => t.Media == TrackMedia.Audio).Id;
        int saves = 0;
        doc.Edited += () => saves++;
        int baseline = doc.Sequences.Count;
        string movie = Path.Combine(Path.GetDirectoryName(mono)!, "sync0.mov");
        var drop = doc.CreateFromMedia(true, [], [mono, movie], bin);
        var created = doc.Sequences.Single(s => s.Id == drop);
        var videoSource = doc.Sources.Single(i => i.Width > 0);
        if (created.Width != videoSource.Width || created.Height != videoSource.Height ||
            !created.FrameRate.Equals(videoSource.Rate) || saves != 1 ||
            doc.Tracks(drop).SelectMany(t => t.Blocks).Count(b => b.IsClip) != 3)
            throw new Exception("Auto sequence batch / linked audio");
        doc.Undo();
        if (doc.Sources.Count != 0 || doc.Sequences.Count != baseline) throw new Exception($"Auto sequence batch undo {doc.Sources.Count} {doc.Sequences.Count} vs {baseline}");
        doc.Redo();
        var original = doc.Sequences.Single(s => s.Id == scene);
        var footage = doc.Sources.Single(i => i.Width > 0);
        var next = doc.CreateFromMedia(false, [footage], [], null, (_,_,_) => (2, 4));
        var defaultSequence = doc.Sequences.Single(s => s.Id == next);
        if (defaultSequence.Width != 1920 || defaultSequence.Height != 1080 ||
            Oak.Application.FrameTime.Count(doc.Length(next), defaultSequence.FrameRate) != 4 ||
            doc.Sequences.Single(s => s.Id == scene) != original || doc.Length(scene).Numerator != 0)
            throw new Exception("Default sequence or in/out marks");
        doc.Undo();
        doc.Undo();
        var audioOnly = doc.CreateFromMedia(true, [], [mono], null);
        if (doc.Tracks(audioOnly).Single(t => t.Media == TrackMedia.Audio && t.Index == 0).Blocks.All(b => !b.IsClip))
            throw new Exception("Audio-only drop");
        doc.Undo();
        var beforeRejectedDrop = doc.Revision;
        try { doc.CreateFromMedia(true, [], [mono, movie], bin, (_,_,_) => (0, -1)); throw new Exception("Invalid range accepted"); }
        catch (InvalidOperationException) { }
        if (doc.Revision != beforeRejectedDrop || doc.Sources.Count != 0 || doc.Sequences.Count != baseline) throw new Exception("Drop rollback");
        saves = 0;
        Console.WriteLine("AUTO_SEQUENCE_OK");
        var items = doc.ImportFiles([mono, stereo], bin, doc.Sequences.Single(s => s.Id == scene), laneId, 15);
        if (items.Length != 2 || saves != 1 || batch.BinEntries().Count(e => e.Parent == bin) != 2 ||
            Oak.Application.FrameTime.Count(doc.Length(scene), new Rational(30, 1)) != 75)
            throw new Exception("Batch drop did not import and place both clips");
        doc.Undo();
        if (doc.Sources.Count != 0 || doc.Length(scene).Numerator != 0) throw new Exception("Batch undo");
        batch.SetTrack(laneId, TrackSwitch.Locked, true);
        try { doc.ImportFiles([mono, stereo], bin, doc.Sequences.Single(s => s.Id == scene), laneId, 0); throw new Exception("Locked drop"); }
        catch (InvalidOperationException) { }
        if (doc.Sources.Count != 0) throw new Exception("Partial batch left in bin");
        var shots = doc.ImportFiles([Path.Combine(Path.GetDirectoryName(mono)!, "sync0.mov"),
            Path.Combine(Path.GetDirectoryName(mono)!, "sync1.mov")], null);
        var audio = Synchronization.CameraAudio(shots, default);
        var dual = doc.ImportFiles([Path.Combine(Path.GetDirectoryName(mono)!, "dual.mov")], null).Single();
        if (doc.AudioStreamCount(dual.Id) != 2) throw new Exception("Camera audio stream count");
        foreach (Footage[] pair in new[] { new[] { shots[0], dual }, new[] { dual, shots[0] } })
        {
            var result = Synchronization.CameraAudio(pair, default, pair.Select(x => doc.AudioStreamCount(x.Id)).ToArray());
            if (Math.Abs(result[Array.IndexOf(pair, dual)] - .5) > .015)
                throw new Exception("Failed to find the live microphone");
        }
        var timecodes = Synchronization.CameraTimecodes(shots.Select(f => doc.SourceTimecode(f.Id) ??
            throw new Exception("No timecode")).ToArray());
        if (audio[0] != 0 || Math.Abs(audio[1] - .5) > .015 || timecodes[0] != 0 || Math.Abs(timecodes[1] - .5) > .001)
            throw new Exception($"Unexpected offsets {audio[0]}, {audio[1]}, {timecodes[0]}, {timecodes[1]}");
        var host = doc.CreateMulticam(null, shots.Select(f => f.Id).ToArray(), "Sync", audio);
        var camera = doc.CameraAt(host, new(1,1)) ?? throw new Exception("No camera");
        var angleTracks = doc.Tracks(camera.SourceSequence).Where(t => t.Media == TrackMedia.Video).ToArray();
        if (!angleTracks.Any(t => t.Blocks.Any(b => Math.Abs((double)b.Start.Numerator / b.Start.Denominator - .5) < .001)))
            throw new Exception("Missing camera offset");
        doc.SwitchAngle(host, new(1,1), 1, true);
        if (doc.Tracks(host).SelectMany(t => t.Blocks).Count(b => b.IsClip) != 4) throw new Exception("Missing audio cut");
        long revision = doc.Revision;
        int edits = 0;
        doc.Edited += () => edits++;
        doc.SwitchAngle(host, new(1, 1), 1, true);
        var beforeCaption = doc.ReadCaptions(host);
        doc.ReplaceCaptions(host, beforeCaption, doc.ReadCaptions(host));
        if (doc.Revision != revision || edits != 0) throw new Exception("No-op created an undo branch");
        var withCaption = beforeCaption.AddTrack("Captions");
        doc.ReplaceCaptions(host, beforeCaption, withCaption);
        try { doc.ReplaceCaptions(host, beforeCaption, withCaption); throw new Exception("Stale captions accepted"); }
        catch (InvalidOperationException) { }
        if (doc.Revision != revision + 1 || edits != 1) throw new Exception("Stale edit dirtied history");
        doc.Undo();
        doc.Undo();
        if (doc.CameraAt(host, new(1, 1))?.Current != 0 || doc.ReadCaptions(host).Tracks.Count != 0)
            throw new Exception("Caption/camera undo after rejected change");
        Console.WriteLine("CAMERA_SYNC_OK");
        Console.WriteLine("BIN_ROUTING_OK");
    }

    // Run in a fresh process before changing any project color settings.
    /// <summary>Verify that grading survives project operations.</summary>
    private static void CheckGrading(string folder, bool log)
    {
        using var session = EditorSession.Create();
        var source = session.Import(Path.Combine(folder, "sync0.mov"));
        var seq = session.CreateSequence("Grading", 96, 64, new(30, 1));
        var clip = session.PlaceVideo(source, 0, 0, 3);
        // Measure the rendered green channel.
        float Green() => session.RenderAsync(seq, new(0, 1), 96, 64).GetAwaiter().GetResult().Pixels.Span[501];
        var before = Green();
        var type = log ? "OCIO_NAMESPACEgradingtransformlog" : "ociogradingtransformlinear";
        var node = session.InsertEffect(session.Graph(seq, clip), "org.olivevideoeditor.Olive." + type);
        if (Math.Abs(Green() - before) > .001) throw new Exception("Non-neutral default " + type);
        string prefix = log ? "OCIO_NAMESPACE_grading_primary_" : "ocio_grading_primary_";
        // Update the test effect parameter.
        void Set(string input, string value) =>
            session.SetParameter(session.Graph(seq, clip), node, input, -1, value);
        // Exercise every primary control, including dependent ones. A pivot
        // needs non-neutral contrast and a clamp needs its enable switch.
        foreach (var (key, value) in new (string, string)[]
        {
            ("contrast", "1.5 1 1 1"), ("saturation", "0"), ("pivot", ".4"),
            ("clampBlack", ".1"), ("clampWhite", ".12"),
            (log ? "gamma" : "offset", log ? "1.5 1 1 1" : ".15 0 0 0")
        })
        {
            var field = session.Parameters(session.Graph(seq, clip), node).Single(f => f.Id == prefix + key);
            var toggle = key switch { "clampBlack" => "clamp_black_enable_in", "clampWhite" => "clamp_white_enable_in", _ => null };
            if (toggle != null) Set(toggle, "1");
            if (key == "pivot") Set(prefix + "contrast", "1.5 1 1 1");
            var initial = Green();
            Set(field.Id, value);
            if (!(Math.Abs(Green() - initial) > .001)) throw new Exception("Inactive control " + field.Id);
            Set(field.Id, field.Value);
            if (toggle != null) Set(toggle, "0");
            if (key == "pivot") Set(prefix + "contrast", "1 1 1 1");
        }
        session.SetParameter(session.Graph(seq, clip), node,
            log ? "OCIO_NAMESPACE_grading_primary_brightness" : "ocio_grading_primary_exposure",
            -1, log ? "0.4 0 0 0" : "-2 0 0 0");
        var after = Green();
        if (!(log ? after > before + .1 : after < before - .1)) throw new Exception("No preview change " + type);
        session.ExportAsync(seq, Path.Combine(folder, log ? "log.mp4" : "linear.mp4"),
            ExportPreset.H264, false).GetAwaiter().GetResult();
        EditHistory.Clear();
        Console.WriteLine($"GRADE_PREVIEW {type} {before} {after}");
    }

    /// <summary>Check rendered brightness.</summary>
    private static void CheckLight(string folder)
    {
        using var session = EditorSession.Create();
        var source = session.Import(Path.Combine(folder, "sync0.mov"));
        var seq = session.CreateSequence("Light", 96, 64, new(30,1));
        var clip = session.PlaceVideo(source, 0, 0, 3);
        // Render an export for comparison.
        void Export(EditorSession owner, ulong id, string name) =>
            owner.ExportAsync(id, Path.Combine(folder, name + ".mp4"), ExportPreset.H264, false).GetAwaiter().GetResult();
        Export(session, seq, "before-light");
        var light = session.InsertEffect(session.Graph(seq, clip), "org.olivevideoeditor.Olive.basiclight");
        session.SetParameter(session.Graph(seq, clip), light, "exposure_in", -1, "-2");
        var ove = session.CaptureOve();
        EditHistory.Clear();
        using var reopened = EditorSession.RestoreOve(ove);
        var saved = reopened.VideoSequences().Single(s => s.Name == "Light");
        Export(reopened, saved.Id, "after-light");
        EditHistory.Clear();
    }
}
