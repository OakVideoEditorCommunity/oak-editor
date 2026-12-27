using Quercus;

internal static class TrackChecks
{
    /// <summary>Identify rendered media by its color.</summary>
    public static void Color(string file, string hdr, string whitePq, string whiteHlg)
    {
        using var session = EditorSession.Create();
        ulong source = session.Import(file), pq = session.Import(hdr);
        ulong seq = session.CreateSequence("Color", 64, 32, new(30, 1));
        session.PlaceVideo(source, 0, 0, 2);
        session.PlaceVideo(pq, 0, 2, 4);
        session.PlaceVideo(source, 0, 4, 6);
        foreach (var (id, frame) in new[] { (source, 0), (seq, 0), (seq, 1), (seq, 2), (seq, 4) })
        {
            var image = session.RenderAsync(id, new(frame, 30), 64, 32).GetAwaiter().GetResult();
            if (image.IsPq != (frame == 2)) throw new Exception($"Incorrect signal at {frame}");
            if (image.IsPq) continue;
            var rgb = image.Pixels.Span;
            foreach (int x in new[] { 8, 24, 40, 56 })
            for (int channel = 0; channel < 3; channel++)
            {
                int expected = channel switch { 0 => x * 4, 1 => 96, _ => 224 - x * 2 };
                double actual = rgb[x * 4 + channel] * 255;
                if (!(Math.Abs(actual - expected) < 2))
                    throw new Exception($"SDR channel {channel} at {x}: {actual}, expected {expected}");
            }
        }
        var overlay = session.PlaceVideo(source, 1, 2, 4);
        var alpha = session.InsertEffect(session.Graph(seq, overlay), "org.olivevideoeditor.Olive.opacity");
        session.SetParameter(session.Graph(seq, overlay), alpha, "opacity_in", -1, "0.5");
        var mixed = session.RenderAsync(seq, new(2, 30), 64, 32).GetAwaiter().GetResult();
        if (!mixed.IsPq || !(mixed.Pixels.Span[40 * 4] is > .1f and < .6f))
            throw new Exception($"Mixed light {mixed.IsPq} {mixed.Pixels.Span[40 * 4]}");
        var bottom = session.Tracks(seq).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        session.SetTrack(bottom.Id, TrackSwitch.Muted, true);
        if (session.RenderAsync(seq, new(2, 30), 64, 32).Result.IsPq)
            throw new Exception("Muted HDR layer affected SDR output");
        EditHistory.Undo();
        if (!session.RenderAsync(seq, new(2, 30), 64, 32).Result.IsPq)
            throw new Exception("Cache hit lost HDR transfer");
        foreach (string path in new[] { whitePq, whiteHlg })
        {
            var white = session.Import(path);
            var frame = session.RenderAsync(white, new(0, 1), 64, 32).Result;
            var thumb = session.ThumbnailAsync(white, new(0, 1), 64, 32).Result;
            if (!frame.IsPq || thumb.IsPq) throw new Exception("Reference white transfer");
            for (int c = 0; c < 3; c++)
                if (!(Math.Abs(frame.Pixels.Span[c] * 1023 - 594) < 2 && thumb.Pixels.Span[c] is > .93f and < .96f))
                    throw new Exception($"Reference white {frame.Pixels.Span[c]} {thumb.Pixels.Span[c]}");
        }
        Console.WriteLine("SDR_COLOR_CUTS_OK");
    }

    /// <summary>Measure audio peaks for track comparisons.</summary>
    public static void Peaks(string file)
    {
        var wave = Waveform.Extract(file);
        if (wave.Count != 188 || wave.Range(0, .01).High < .08 || wave.Range(.99, 1).Low > -.08)
            throw new Exception($"Unexpected 48 kHz tone envelope {wave.Count}");
        try { Waveform.Extract(file, 1); throw new Exception("Missing audio stream succeeded"); }
        catch (IOException) { }
    }

    /// <summary>Exercise sequence in and out markers.</summary>
    private static void SequenceMarks()
    {
        byte[] saved;
        using (var editor = EditorSession.Create())
        {
            var a = editor.CreateSequence("Same", 64, 32, new(30, 1));
            editor.Marker(a, new(1, 30), "A & B");
            editor.WorkArea(a, new(1, 30), new(10, 30), true);
            var b = editor.CreateSequence("Same", 128, 64, new(30, 1));
            if (editor.Markers(b).Count != 0 || editor.WorkArea(b) != null) throw new Exception("Leaked sequence marks");
            editor.Marker(b, new(2, 30), "B 🎬");
            if (editor.Markers(a).Single().Label != "A & B") throw new Exception("Lost first sequence");
            EditHistory.Undo();
            if (editor.Markers(b).Count != 0 || editor.Markers(a).Count != 1) throw new Exception("Undo wrong sequence");
            EditHistory.Redo();
            editor.WorkArea(b, new(2, 30), new(20, 30), true);
            saved = editor.CaptureOve();
        }
        using var loaded = EditorSession.RestoreOve(saved);
        foreach (var seq in loaded.VideoSequences())
        {
            int start = seq.Width == 64 ? 1 : 2;
            var mark = loaded.Markers(seq.Id).Single();
            var area = loaded.WorkArea(seq.Id) ?? throw new Exception("Lost range");
            if (mark.Label != (start == 1 ? "A & B" : "B 🎬") ||
                Oak.Application.FrameTime.Count(mark.Time, seq.FrameRate) != start ||
                Oak.Application.FrameTime.Count(area.Start, seq.FrameRate) != start ||
                Oak.Application.FrameTime.Count(area.End, seq.FrameRate) != start * 10)
                throw new Exception("Sequence state mismatch");
        }
        if (loaded.VideoSequences().Count != 2) throw new Exception("Missing sequence");
        Console.WriteLine("SEQUENCE_MARKS_OK");
    }

    /// <summary>Check how paste chooses target tracks.</summary>
    public static void PasteTargets(string path)
    {
        using var session = EditorSession.Create();
        ulong source = session.Import(path);
        ulong seq = session.CreateSequence("Paste targets", 64, 32, new(30, 1));
        session.PlaceLinked(source, 0, 10);
        // Resolve a destination lane.
        TimelineTrack Track(TrackMedia media, int index) =>
            session.Tracks(seq).Single(t => t.Media == media && t.Index == index);
        ulong original = Track(TrackMedia.Video, 0).Blocks.Single().Id;
        session.CopyTimeline(seq, [original]);

        session.AddTrack(TrackMedia.Video);
        ulong videoTarget = Track(TrackMedia.Video, 1).Id;
        session.PasteTimeline(seq, 20, true, videoTarget);
        if (Track(TrackMedia.Video, 1).Blocks.Count != 1 ||
            Track(TrackMedia.Video, 0).Blocks.Count != 1 ||
            Track(TrackMedia.Audio, 0).Blocks.Count != 2)
            throw new Exception($"Insert paste ignored the selected video track: target={Track(TrackMedia.Video, 1).Id}/{videoTarget}, " +
                $"target clips={Track(TrackMedia.Video, 1).Blocks.Count}, V1={Track(TrackMedia.Video, 0).Blocks.Count}, A1={Track(TrackMedia.Audio, 0).Blocks.Count}");
        EditHistory.Undo();

        ulong audioTarget = Track(TrackMedia.Audio, 1).Id;
        session.PasteTimeline(seq, 20, false, audioTarget);
        if (Track(TrackMedia.Audio, 1).Blocks.Count != 1 ||
            Track(TrackMedia.Audio, 0).Blocks.Count != 1 ||
            Track(TrackMedia.Video, 0).Blocks.Count != 2)
            throw new Exception("Paste ignored the selected audio track");
        EditHistory.Undo();

        var captions = session.ReadCaptions(seq);
        session.ReplaceCaptions(seq, captions, captions.AddTrack("Captions"));
        ulong subtitleTarget = session.Tracks(seq).Single(t => t.Media == TrackMedia.Subtitle).Id;
        session.PasteTimeline(seq, 20, false, subtitleTarget);
        if (Track(TrackMedia.Video, 0).Blocks.Count != 2 || Track(TrackMedia.Audio, 0).Blocks.Count != 2)
            throw new Exception("A subtitle selection blocked the original media paste target");
        EditHistory.Undo();

        ulong a1Clip = Track(TrackMedia.Audio, 0).Blocks.Single().Id;
        ulong a2Clip = session.PlaceAudio(source, 1, 0, 6);
        ulong a3 = session.AddTrack(TrackMedia.Audio);
        ulong a4 = session.AddTrack(TrackMedia.Audio);
        session.CopyTimeline(seq, [a1Clip, a2Clip], followLinks: false);

        // Verify that a refused command leaves the timeline unchanged.
        void CheckUnchanged(IReadOnlyList<TimelineTrack> before, long position)
        {
            var after = session.Tracks(seq);
            if (EditHistory.Position != position || before.Count != after.Count ||
                before.Zip(after).Any(pair => pair.First.Id != pair.Second.Id ||
                    pair.First.Locked != pair.Second.Locked || !pair.First.Blocks.SequenceEqual(pair.Second.Blocks)))
                throw new Exception("Multi-track paste left changes after rejection or undo");
        }

        // Require rejection of an unsupported operation.
        void Refuses(ulong target, bool insert)
        {
            var before = session.Tracks(seq);
            long position = EditHistory.Position;
            try { session.PasteTimeline(seq, 20, insert, target); throw new Exception("Invalid paste accepted"); }
            catch (InvalidOperationException ex) when (ex.Message == "Missing or locked destination") { }
            CheckUnchanged(before, position);
        }

        foreach (bool insert in new[] { false, true })
        {
            var before = session.Tracks(seq);
            long position = EditHistory.Position;
            session.PasteTimeline(seq, 20, insert, a3);
            foreach (var (index, end) in new[] { (2, 30), (3, 26) })
            {
                var pasted = Track(TrackMedia.Audio, index).Blocks.Single();
                if (!pasted.IsClip || Oak.Application.FrameTime.Count(pasted.Start, new(30, 1)) != 20 ||
                    Oak.Application.FrameTime.Count(pasted.End, new(30, 1)) != end)
                    throw new Exception($"Wrong clip on A{index + 1} after paste (insert={insert})");
            }
            EditHistory.Undo();
            CheckUnchanged(before, position);
            Refuses(a4, insert);
        }

        session.SetTrack(a4, TrackSwitch.Locked, true);
        Refuses(a3, false);
        Refuses(a3, true);
        EditHistory.Undo();

        Console.WriteLine("PASTE_TARGET_TRACK_OK");
    }

    /// <summary>Exercise timeline track editing through the SDK.</summary>
    public static void Run(string path)
    {
        SequenceMarks();
        PasteTargets(path);
        TransitionChecks.Run(path);
        using var session = EditorSession.Create();
        Peaks(path);
        var source = session.Import(path);
        var image = session.ThumbnailAsync(source, new(0, 1), 96, 48).GetAwaiter().GetResult();
        var rgba = image.Pixels.Span;
        int center = (24 * 96 + 48) * 4;
        if (image.IsPq || rgba.Length != 96 * 48 * 4 || !(rgba[center] > .5 && rgba[center + 2] < .3))
            throw new Exception($"Thumbnail color {rgba[center]} {rgba[center + 1]} {rgba[center + 2]}");
        try { session.ThumbnailAsync(source, new(0, 1), 513, 1); throw new Exception("Oversized thumbnail"); }
        catch (ArgumentOutOfRangeException) { }
        var seq = session.CreateSequence("Linked", 64, 32, new(30000, 1001));
        // Resolve the current test track.
        TimelineTrack Track(TrackMedia kind) => session.Tracks(seq).Single(t => t.Media == kind && t.Index == 0);
        foreach (var media in new[] { TrackMedia.Audio, TrackMedia.Video })
        {
            int count = session.Tracks(seq).Count;
            ulong added = session.AddTrack(media);
            if (session.Tracks(seq).Single(t => t.Id == added).Media != media) throw new Exception("Track type");
            EditHistory.Undo();
            if (session.Tracks(seq).Count != count) throw new Exception("Add track undo");
            EditHistory.Redo();
            if (session.Tracks(seq).Count != count + 1) throw new Exception("Add track redo");
        }
        try { session.AddTrack(TrackMedia.Subtitle); throw new Exception("Subtitle bypass"); }
        catch (ArgumentException) { }
        session.PlaceLinked(source, 0, 29);
        ulong audio = Track(TrackMedia.Audio).Id, video = Track(TrackMedia.Video).Id;
        var targets = new HashSet<ulong> { audio, video };
        // Verify that the expected source signal survives editing.
        void CheckSignal(string step) { if (session.MixAsync(seq, 0, 4800).Result.Max() < .01) throw new Exception(step + " silent"); }
        CheckSignal("before");
        var originalClip = Track(TrackMedia.Video).Blocks.Single().Id;
        ulong copiedAudio = Track(TrackMedia.Audio).Blocks.Single().Id;
        session.SetClipPan(session.AudioEffects(seq, copiedAudio), -.5);
        session.ClipCommand(seq, [originalClip], EditOperation.RenameBlocks, "Clipboard 🎞");
        long historyBeforeTransition = EditHistory.Position;
        session.ClipCommand(seq, [originalClip], EditOperation.AddDefaultTransition, "", 1, transitionSeconds: 0.25m);
        if (EditHistory.Position <= historyBeforeTransition) throw new Exception("Transition did not reach the engine");
        EditHistory.Undo();
        if (EditHistory.Position != historyBeforeTransition) throw new Exception("Transition undo");
        session.CopyTimeline(seq, [originalClip]);
        foreach (bool insert in new[] { false, true })
        {
            session.PasteTimeline(seq, 30, insert);
            if (Track(TrackMedia.Video).Blocks.Count != 2 || Track(TrackMedia.Audio).Blocks.Count != 2)
                throw new Exception("Linked paste lost media");
            var pastedAudio = Track(TrackMedia.Audio).Blocks.Single(b => b.Id != copiedAudio);
            var pastedVideo = Track(TrackMedia.Video).Blocks.Single(b => b.Id != originalClip);
            if (session.AudioEffects(seq, pastedAudio.Id).Pan != -.5 || pastedVideo.Name != "Clipboard 🎞" ||
                !session.LinkedBlocks(pastedVideo.Id).Contains(pastedAudio.Id))
                throw new Exception($"Clipboard did not restore audio, label and links {pastedVideo.Name}");
            EditHistory.Undo();
            if (Track(TrackMedia.Video).Blocks.Count != 1 || Track(TrackMedia.Audio).Blocks.Count != 1)
                throw new Exception("Paste undo");
            CheckSignal("paste " + insert);
        }
        EditHistory.Undo();
        EditHistory.Undo();
        session.WorkArea(seq, new(0, 1), new(1, 2), true);
        if (session.WorkArea(seq) is not { } area || Oak.Application.FrameTime.Count(area.End, new(30, 1)) != 15)
            throw new Exception("Work area");
        EditHistory.Undo();
        if (session.WorkArea(seq) != null) throw new Exception("Work area undo");
        session.Marker(seq, new(0, 1), "Start");
        if (session.Markers(seq) is not [{ Label: "Start" }]) throw new Exception("Missing marker");
        session.Marker(seq, new(0, 1), null);
        if (session.Markers(seq).Count != 0) throw new Exception("Marker not removed");
        CheckSignal("marker");
        var originalAudio = Track(TrackMedia.Audio).Blocks.Single().Id;
        foreach (bool ripple in new[] { false, true })
        {
            session.DeleteRange(seq, 0, 29, ripple);
            for (int cycle = 0; cycle < 2; cycle++)
            {
                if (cycle > 0) EditHistory.Redo();
                if (Track(TrackMedia.Video).Blocks.Count != 0 || Track(TrackMedia.Audio).Blocks.Count != 0)
                    throw new Exception("Delete work area");
                EditHistory.Undo();
                CheckSignal("work area undo");
                if (Track(TrackMedia.Video).Blocks.Single().FootageId != source ||
                    Track(TrackMedia.Audio).Blocks.Single().FootageId != source ||
                    !session.LinkedBlocks(originalClip).Contains(originalAudio) ||
                    !session.LinkedBlocks(originalAudio).Contains(originalClip))
                    throw new Exception("Source or link lost on work area undo");
            }
        }
        session.SetTrack(audio, TrackSwitch.Muted, true);
        if (!Track(TrackMedia.Audio).Muted || session.MixAsync(seq, 0, 4800).Result.Any(x => x != 0))
            throw new Exception("Muted audio leaked");
        EditHistory.Undo();
        if (Track(TrackMedia.Audio).Muted || session.MixAsync(seq, 0, 4800).Result.Max() < .01)
            throw new Exception("Mute undo");
        // Sample the video signal's red channel.
        float Red() => session.RenderAsync(seq, new(0, 1), 64, 32).GetAwaiter().GetResult().Pixels.Span[0];
        float visible = Red();
        session.SetTrack(video, TrackSwitch.Muted, true);
        if (visible < .05f || Red() >= .05f) throw new Exception($"Hidden video {visible}/{Red()}");
        EditHistory.Undo();
        if (Red() != visible) throw new Exception("Video output undo");
        ulong other = session.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Index == 1).Id;
        session.SetTrack(other, TrackSwitch.Solo, true);
        if (session.MixAsync(seq, 0, 4800).Result.Any(x => x != 0)) throw new Exception("Solo leaked A1");
        EditHistory.Undo();
        session.SetTrack(audio, TrackSwitch.Solo, true);
        if (!Track(TrackMedia.Audio).Solo || session.MixAsync(seq, 0, 4800).Result.Max() < .01) throw new Exception("Solo");
        EditHistory.Undo();
        try { session.SetTrack(video, TrackSwitch.Solo, true); throw new Exception("Video solo"); }
        catch (EditException) { }
        try { session.SetTrack(audio, (TrackSwitch)42, true); throw new Exception("Unknown flag"); }
        catch (ArgumentOutOfRangeException) { }
        try { session.SplitTargets(seq, targets, -1); throw new Exception("Negative split"); }
        catch (ArgumentOutOfRangeException) { }
        session.SetTrack(audio, TrackSwitch.Locked, true);
        if (!Track(TrackMedia.Audio).Locked || session.SplitTargets(seq, targets, 14) != 1 ||
            Track(TrackMedia.Audio).Blocks.Count != 1 || Track(TrackMedia.Video).Blocks.Count != 2)
            throw new Exception("Split locked track");
        EditHistory.Undo();
        EditHistory.Undo();
        long before = EditHistory.Position;
        if (session.SplitTargets(seq, new HashSet<ulong>(), 14) != 0 ||
            session.SplitTargets(seq, targets, 0) != 0 || session.SplitTargets(seq, targets, 29) != 0 ||
            EditHistory.Position != before) throw new Exception("No-op split history");
        // Check related video and audio clips together.
        void CheckPair(int count)
        {
            var v = Track(TrackMedia.Video).Blocks;
            var a = Track(TrackMedia.Audio).Blocks;
            if (a.Count != count || v.Count != count) throw new Exception("Pair count");
            for (int i = 0; i < count; i++)
            {
                if (v[i].Video is not { } picture || picture.Footage != source || picture.Width != 64 ||
                    picture.Height != 32 || !picture.MediaIn.Equals(v[i].Start) || a[i].Video != null)
                    throw new Exception($"Thumbnail mapping {i} {v[i].Video}");
                if (a[i].Audio is not { } sound || sound.Path != Path.GetFullPath(path) || sound.Speed != 1 || sound.Reversed ||
                    Math.Abs(sound.MediaIn - i * 14014.0 / 30000) > 1e-8 || v[i].Audio != null)
                    throw new Exception($"Source mapping {i} {a[i].Audio} vs {path}");
                if (session.LinkedBlocks(a[i].Id).Single() != v[i].Id ||
                    session.LinkedBlocks(v[i].Id).Single() != a[i].Id) throw new Exception("Missing link");
                if (i == 1 && (v[i].Start.Numerator * 30000 != 14014 * v[i].Start.Denominator ||
                    !v[i].Start.Equals(a[i].Start))) throw new Exception("Nonintegral cut lost precision");
            }
        }
        CheckPair(1);
        ulong videoId = Track(TrackMedia.Video).Blocks.Single().Id;
        ulong audioId = Track(TrackMedia.Audio).Blocks.Single().Id;
        session.EditClips(seq, [videoId, audioId], ClipAction.ToggleEnabled);
        if (Track(TrackMedia.Video).Blocks.Single().Enabled || Track(TrackMedia.Audio).Blocks.Single().Enabled)
            throw new Exception("Linked disable");
        session.EditClips(seq, [audioId, videoId], ClipAction.ToggleEnabled);
        if (!Track(TrackMedia.Video).Blocks.Single().Enabled || !Track(TrackMedia.Audio).Blocks.Single().Enabled)
            throw new Exception("Linked enable");
        session.EditClips(seq, [videoId, audioId], ClipAction.ToggleLinks);
        if (session.LinkedBlocks(videoId).Count != 0) throw new Exception("Unlink");
        try { session.EditClips(seq, [videoId], ClipAction.ToggleLinks); throw new Exception("Single clip link"); }
        catch (InvalidOperationException) { }
        session.EditClips(seq, [videoId, audioId], ClipAction.ToggleLinks);
        CheckPair(1);
        for (int i = 0; i < 4; i++) EditHistory.Undo();
        CheckPair(1);
        if (session.SplitTargets(seq, targets, 14) != 2 || EditHistory.Position != before + 1 ||
            session.SplitTargets(seq, targets, 14) != 0) throw new Exception("Paired cut history");
        CheckPair(2);
        EditHistory.Undo();
        CheckPair(1);
        EditHistory.Redo();
        CheckPair(2);
        var initial = Track(TrackMedia.Video).Blocks.ToArray();
        var sounds = Track(TrackMedia.Audio).Blocks.ToArray();
        var ids = initial.Select(b => b.Id).ToArray();
        var windows = session.SyncWindows(seq, ids, SyncMethod.Waveform);
        if (windows.Length != 2 || windows.Any(w => w.Audio == null)) throw new Exception("Sync linked sources");
        var aligned = Synchronization.SourceTimes([
            windows[0] with { Timecode = new(10, 1), MediaIn = new(1, 1) },
            windows[1] with { Timecode = new(12, 1), MediaIn = new(0, 1) }]);
        if (aligned[0].Start.Numerator != 0 || aligned[1].Start.Numerator != aligned[1].Start.Denominator)
            throw new Exception("Source time synchronization");
        var random = new Random(53);
        var envelope = Enumerable.Range(0, 120).Select(_ => random.NextDouble()).ToArray();
        var match = Synchronization.Match(envelope, envelope[5..], new(1, 1), ids[1], true);
        if (match.Start.Numerator * 4 != 5 * match.Start.Denominator || match.Speed != 1)
            throw new Exception($"Waveform alignment {match.Start.Numerator}/{match.Start.Denominator}");
        var reverse = Synchronization.Match(envelope[5..], envelope, new(1, 1), ids[0], false);
        if (reverse.Start.Numerator * 4 != 3 * reverse.Start.Denominator) throw new Exception("Reverse waveform lag");
        double[] shortClip = [0, 1, .5, 0, .25, .75];
        var same = Synchronization.Match(shortClip, shortClip, new(0, 1), ids[1], false);
        if (same.Start.Numerator != 0) throw new Exception("Spurious short correlation");
        var noise = Enumerable.Range(0, 120).Select(_ => random.NextDouble()).ToArray();
        var signals = new Queue<double[]>([envelope, noise, envelope[5..]]);
        var valid = Synchronization.Align([windows[0], windows[1], windows[1] with { Clip = 123 }],
            _ => signals.Dequeue(), true, default);
        if (valid.Length != 1 || valid[0].Clip != 123) throw new Exception("Weak waveform vetoed a good match");
        try { Synchronization.Match([], [], new(0, 1), 1, false); throw new Exception("Empty audio"); }
        catch (InvalidDataException) { }
        try { Synchronization.Match(envelope, new double[120], new(0, 1), 1, true); throw new Exception("Silent audio"); }
        catch (InvalidDataException) { }
        try
        {
            Synchronization.Match([2,7,2,7,1,3,1,8,5,3,6,9], [8,8,0,2,1,7,6,6,2,6,6,2], new(1, 1), 1, true);
            throw new Exception("Short stretch false positive");
        }
        catch (InvalidDataException) { }
        var sample = Waveform.Extract(path);
        if (Synchronization.Envelope(windows[0].Audio!, sample, default).Length == 0)
            throw new Exception("Empty envelope");
        var sync = new SyncPosition(ids[1], new(16 * 1001, 30000), 1);
        try { session.ApplySync(seq, [sync with { Speed = 2 }]); throw new Exception("Insufficient handles"); }
        catch (InvalidOperationException) { }
        session.ApplySync(seq, [sync with { Speed = .9 }]);
        EditHistory.Undo();
        session.ApplySync(seq, [sync]);
        if (Track(TrackMedia.Video).Blocks[1].Start.Numerator * 30000 !=
            16 * 1001 * Track(TrackMedia.Video).Blocks[1].Start.Denominator) throw new Exception("Apply sync");
        EditHistory.Undo();
        try { session.ApplySync(seq, [sync, sync with { Speed = -1 }]); throw new Exception("Bad sync accepted"); }
        catch (InvalidOperationException) { }
        if (!Track(TrackMedia.Video).Blocks.SequenceEqual(initial) || !Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds))
            throw new Exception("Sync rollback");
        Console.WriteLine("SYNC_OK");
        // Verify edit rejection for the current fixture.
        void Refuses(Action action)
        {
            long position = EditHistory.Position;
            try { action(); throw new Exception("Invalid source edit accepted"); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { }
            if (EditHistory.Position != position || !Track(TrackMedia.Video).Blocks.SequenceEqual(initial) ||
                !Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds)) throw new Exception("Partial source edit");
        }
        Refuses(() => session.EditSource(seq, source, null, null, 1, 5, 0, false));
        Refuses(() => session.EditSource(seq, source, null, audio, 1, 5, 0, true));
        Refuses(() => session.EditSource(seq, source, video, audio, -1, 5, 0, false));
        Refuses(() => session.EditSource(seq, source, video, audio, 1, 0, 0, false));
        Refuses(() => session.EditSource(seq, source, video, audio, 1, 5, -1, false));
        Refuses(() => session.EditSource(seq, source, audio, video, 1, 5, 0, false));
        Refuses(() => Synchronization.SourceTimes([]));
        Refuses(() => Synchronization.Waveforms([], true, default));
        Refuses(() => session.ApplySync(seq, [sync with { Start = new(-1, 1) }]));
        Refuses(() => session.ApplySync(seq, [sync with { Start = default }]));
        Refuses(() => session.ApplySync(seq, [sync with { Speed = double.NaN }]));
        Refuses(() => session.PrecisionEdit(seq, ids[1], PrecisionTool.Roll, false, 1));
        Refuses(() => session.PrecisionEdit(seq, ids[0], PrecisionTool.Slip, true, 1000));
        Refuses(() => session.PrecisionEdit(seq, ids[0], PrecisionTool.Slide, true, 20));
        Refuses(() => session.PrecisionAt(seq, ids, true, true, 1));
        session.PrecisionAt(seq, ids, false, true, 0);
        session.PrecisionEdit(seq, ids[0], PrecisionTool.Roll, false, 0);
        session.PrecisionAt(seq, [ids[1]], true, true, 13);
        EditHistory.Undo();
        session.PrecisionEdit(seq, ids[1], PrecisionTool.Slide, true, -1);
        EditHistory.Undo();
        var prior = session.PlanMove(seq, ids);
        ulong destination = session.AddTrack(TrackMedia.Video);
        var vertical = session.PlanMove(seq, [ids[0]]);
        var transfer = new ClipMove.Transfer(ids[0], destination);
        if (vertical.Preview(0, 0, 0, transfer) != 0 ||
            vertical.Preview(0, 0, 0, new(ids[0], audio)) != null)
            throw new Exception("Track type validation");
        vertical.Apply(session, 0, transfer);
        if (session.Tracks(seq).Single(t => t.Id == destination).Blocks.Single().Id != ids[0] ||
            session.LinkedBlocks(ids[0]).Single() != sounds[0].Id || !Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds))
            throw new Exception("Transfer lost A/V links or moved sound");
        EditHistory.Undo();
        CheckPair(2);
        session.SetTrack(destination, TrackSwitch.Locked, true);
        if (session.PlanMove(seq, [ids[0]]).Preview(0, 0, 0, transfer) != null)
            throw new Exception("Locked destination");
        EditHistory.Undo();
        try { prior.Apply(session, 5); throw new Exception("Added empty track ignored"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        var stale = session.PlanMove(seq, ids);
        session.SetTrack(audio, TrackSwitch.Locked, true);
        try { stale.Apply(session, 5); throw new Exception("Stale move"); }
        catch (InvalidOperationException) { }
        try { session.PlanMove(seq, ids); throw new Exception("Locked follower moved"); }
        catch (InvalidOperationException) { }
        session.EditClips(seq, [ids[0], sounds[0].Id], ClipAction.ToggleEnabled);
        if (Track(TrackMedia.Video).Blocks[0].Enabled || !Track(TrackMedia.Audio).Blocks[0].Enabled)
            throw new Exception("Mixed locked selection");
        EditHistory.Undo();
        try { session.EditClips(seq, [.. ids, sounds[0].Id], ClipAction.ToggleLinks); throw new Exception("Partial link"); }
        catch (InvalidOperationException) { }
        session.EditClips(seq, ids, ClipAction.ToggleLinks);
        if (session.LinkedBlocks(ids[0]).Count != 2 || session.LinkedBlocks(sounds[0].Id).Count != 1)
            throw new Exception("External link changed");
        EditHistory.Undo();
        try { session.DeleteClips(seq, ids, ripple: true); throw new Exception("Locked follower rippled"); }
        catch (InvalidOperationException) { }
        try { session.DeleteClips(seq, ids); throw new Exception("Locked follower deleted"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        var plan = session.PlanMove(seq, ids);
        long position = EditHistory.Position;
        if (plan.Moving.Count != 4) throw new Exception("Missing linked group");
        // Validate track structure after an edit.
        void Validate(long delta)
        {
            var v = Track(TrackMedia.Video).Blocks;
            var a = Track(TrackMedia.Audio).Blocks;
            if (v.Count != 2 || a.Count != 2) throw new Exception("Overwritten neighbor");
            for (int i = 0; i < 2; i++)
            {
                long first = (delta + i * 14) * 1001;
                if (v[i].Id != initial[i].Id || a[i].Id != sounds[i].Id ||
                    first * v[i].Start.Denominator != v[i].Start.Numerator * 30000 ||
                    !v[i].Start.Equals(a[i].Start) || v[i].Video != initial[i].Video ||
                    a[i].Audio?.MediaIn != sounds[i].Audio?.MediaIn ||
                    session.LinkedBlocks(a[i].Id).Single() != v[i].Id || session.LinkedBlocks(v[i].Id).Single() != a[i].Id)
                    throw new Exception($"Move drift {delta} at {i}: {v[i]} {a[i]}");
            }
        }
        try { session.CommitDelete([ids[0], seq]); throw new Exception("Deleted sequence"); }
        catch (EditException) { }
        Validate(0);
        if (EditHistory.Position != position) throw new Exception("Delete rollback history");
        session.DeleteClips(seq, [ids[0], sounds[0].Id, ids[0]], ripple: true);
        var shiftedVideo = Track(TrackMedia.Video).Blocks.Single(b => b.IsClip);
        var shiftedAudio = Track(TrackMedia.Audio).Blocks.Single(b => b.IsClip);
        if (shiftedVideo.Start.Numerator != 0 || shiftedAudio.Start.Numerator != 0 ||
            shiftedVideo.Id != ids[1] || shiftedAudio.Id != sounds[1].Id ||
            shiftedVideo.Video != initial[1].Video || shiftedAudio.Audio?.MediaIn != sounds[1].Audio?.MediaIn ||
            session.LinkedBlocks(shiftedVideo.Id).Single() != shiftedAudio.Id || EditHistory.Position != position + 1)
            throw new Exception("Ripple delete must close both gaps in one step");
        EditHistory.Undo();
        Validate(0);
        session.DeleteClips(seq, [ids[0], sounds[0].Id, ids[0]]);
        if (Track(TrackMedia.Video).Blocks.Single(b => b.IsClip) != initial[1] ||
            Track(TrackMedia.Audio).Blocks.Single(b => b.IsClip) != sounds[1])
            throw new Exception("Delete rippled following clips");
        EditHistory.Undo();
        Validate(0);
        session.DeleteClips(seq, ids, ripple: true);
        if (Track(TrackMedia.Video).Blocks.Count != 0 || Track(TrackMedia.Audio).Blocks.Count != 0)
            throw new Exception("Multi-clip ripple left blocks behind");
        EditHistory.Undo();
        Validate(0);
        session.DeleteClips(seq, ids);
        // Require a single history step to clear all remaining clips.
        void Empty()
        {
            if (EditHistory.Position != position + 1 || session.Tracks(seq).Any(t => t.Blocks.Any(b => b.IsClip)))
                throw new Exception("Group delete history");
        }
        Empty();
        EditHistory.Undo();
        Validate(0);
        EditHistory.Redo();
        Empty();
        EditHistory.Undo();
        Validate(0);
        plan.Apply(session, 0);
        if (EditHistory.Position != position) throw new Exception("No-op move history");
        plan.Apply(session, 5);
        if (EditHistory.Position != position + 1) throw new Exception("Group move history");
        Validate(5);
        EditHistory.Undo();
        Validate(0);
        EditHistory.Redo();
        Validate(5);
        session.PlanMove(seq, ids).Apply(session, -5);
        Validate(0);
        // Compare precise edit boundaries and source offsets.
        void Precision(PrecisionTool tool, bool head, long delta, int split, int end, int media)
        {
            long history = EditHistory.Position;
            session.PrecisionEdit(seq, ids[0], tool, head, delta);
            if (EditHistory.Position != history + 1) throw new Exception("Precision history");
            foreach (var kind in new[] { TrackMedia.Video, TrackMedia.Audio })
            {
                var clips = Track(kind).Blocks;
                // Test exact membership on the 30000/1001 frame grid.
                bool At(Rational t, int n) => t.Numerator * 30000 == n * 1001 * t.Denominator;
                if (!At(clips[0].End, split) || !At(clips[1].Start, split) ||
                    !At(clips[1].End, end) || !At(clips[0].MediaIn, media))
                    throw new Exception($"{tool} {kind} " + string.Join(",", new[] { clips[0].End, clips[1].Start, clips[1].End, clips[0].MediaIn }.Select(t => $"{t.Numerator}/{t.Denominator}")));
            }
            EditHistory.Undo();
            if (!Track(TrackMedia.Video).Blocks.SequenceEqual(initial) || !Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds))
                throw new Exception($"Undo {tool}");
        }
        Precision(PrecisionTool.Slip, false, 1, 14, 29, 1);
        Precision(PrecisionTool.Roll, false, 1, 15, 29, 0);
        Precision(PrecisionTool.Ripple, true, 2, 12, 27, 2);
        Precision(PrecisionTool.Ripple, false, -2, 12, 27, 0);
        Precision(PrecisionTool.Slide, false, 1, 15, 29, 0);
        foreach (var tool in Enum.GetValues<PrecisionTool>())
        {
            try { session.PrecisionEdit(seq, ids[0], tool, true, -100); throw new Exception($"Invalid {tool}"); }
            catch (InvalidOperationException) { }
        }
        {
            var drag = session.PlanMove(seq, [ids[1]]);
            if (drag.Moving.Count != 2) throw new Exception("Overwrite move lost linked pair");
            long beforeOverwrite = EditHistory.Position;
            // Convert fixture time to a frame number.
            long Frame(Rational time) => time.Numerator * 30000 / (time.Denominator * 1001);
            // Check which portions survived an overwrite.
            void CheckOverwrite(long[] starts, long[] ends)
            {
                var videos = Track(TrackMedia.Video).Blocks;
                var audios = Track(TrackMedia.Audio).Blocks;
                foreach (var blocks in new[] { videos, audios })
                    if (!blocks.Select(b => Frame(b.Start)).SequenceEqual(starts) ||
                        !blocks.Select(b => Frame(b.End)).SequenceEqual(ends))
                        throw new Exception($"Overwrite bounds {string.Join(",", blocks.Select(b => $"{Frame(b.Start)}-{Frame(b.End)}"))}");
                for (int i = 0; i < starts.Length; i++)
                    if (session.LinkedBlocks(videos[i].Id).Single() != audios[i].Id ||
                        session.LinkedBlocks(audios[i].Id).Single() != videos[i].Id)
                        throw new Exception("Overwrite lost linkage");
            }
            drag.Apply(session, -5);
            if (EditHistory.Position != beforeOverwrite + 1) throw new Exception("Overwrite was not one undo group");
            CheckOverwrite(new long[] { 0, 9 }, new long[] { 9, 24 });
            EditHistory.Undo();
            if (EditHistory.Position != beforeOverwrite) throw new Exception("Overwrite undo history");
            CheckOverwrite(new long[] { 0, 14 }, new long[] { 14, 29 });
            EditHistory.Redo();
            if (EditHistory.Position != beforeOverwrite + 1) throw new Exception("Overwrite redo history");
            CheckOverwrite(new long[] { 0, 9 }, new long[] { 9, 24 });
            EditHistory.Undo();
            // Check a middle punch, a range straddling a linked cut, and a
            // complete overwrite. Source offsets on the remaining tails survive.
            foreach (var (start, end, boundaries) in new (long, long, long[])[]
            {
                (2, 7, [0, 2, 7, 14, 29]), (8, 19, [0, 8, 19, 29]), (0, 29, [0, 29])
            })
            {
                session.EditSource(seq, source, video, audio, start, end - start, 0, false);
                CheckOverwrite(boundaries[..^1], boundaries[1..]);
                foreach (var kind in new[] { TrackMedia.Video, TrackMedia.Audio })
                foreach (var part in Track(kind).Blocks)
                    if (Frame(part.MediaIn) != (Frame(part.Start) == start ? 0 : Frame(part.Start)))
                        throw new Exception("Overwrite lost source offset");
                EditHistory.Undo();
                CheckPair(2);
            }
            session.PlaceTitle(seq, video, 4, 20, "Title", overwrite: true);
            if (Track(TrackMedia.Video).Blocks.Count != 3 || !Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds))
                throw new Exception("Title overwrite damaged audio");
            EditHistory.Undo();
            CheckPair(2);
            session.EditSource(seq, source, video, null, 1, 5, 0, false);
            if (!Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds) || Track(TrackMedia.Video).Blocks.Count != 4)
                throw new Exception("Single lane overwrite affected another lane");
            EditHistory.Undo();
            CheckPair(2);
        }
        foreach (bool insert in new[] { true, false })
        {
            long history = EditHistory.Position;
            session.EditSource(seq, source, video, audio, 2, 5, 1, insert);
            foreach (var kind in new[] { TrackMedia.Video, TrackMedia.Audio })
            {
                var blocks = Track(kind).Blocks;
                var starts = blocks.Select(b => b.Start.Numerator * 30000 / (b.Start.Denominator * 1001)).ToArray();
                if (!starts.SequenceEqual(new long[] { 0, 2, 7, insert ? 19 : 14 }) ||
                    blocks[1].MediaIn.Numerator * 30000 != 1001 * blocks[1].MediaIn.Denominator)
                    throw new Exception($"Insert={insert} {kind} {string.Join(",", starts)}");
            }
            if (EditHistory.Position != history + 1) throw new Exception("Source edit history");
            EditHistory.Undo();
            if (!Track(TrackMedia.Video).Blocks.SequenceEqual(initial) || !Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds))
                throw new Exception("Source undo");
        }
        long beforeTrim = EditHistory.Position;
        var head = session.PlanTrim(seq, ids[0], true);
        if (head.Moving.Count != 2 || head.Earliest != 0 || head.Latest != 13)
            throw new Exception("Head trim range");
        head.Apply(session, 0);
        if (EditHistory.Position != beforeTrim) throw new Exception("No-op trim history");
        try { head.Apply(session, 14); throw new Exception("Trim to nothing"); }
        catch (InvalidOperationException) { }
        try
        {
            session.CommitTrim([head.Moving[0], head.Moving[1] with { Id = seq }], true, 4, []);
            throw new Exception("Invalid linked trim succeeded");
        }
        catch (EditException) { }
        if (EditHistory.Position != beforeTrim || !Track(TrackMedia.Video).Blocks.SequenceEqual(initial) ||
            !Track(TrackMedia.Audio).Blocks.SequenceEqual(sounds)) throw new Exception("Partial trim after rollback");
        session.SetTrack(audio, TrackSwitch.Locked, true);
        try { head.Apply(session, 4); throw new Exception("Stale trim"); }
        catch (InvalidOperationException) { }
        try { session.PlanTrim(seq, ids[0], true); throw new Exception("Locked trim"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        head.Apply(session, 4);
        if (EditHistory.Position != beforeTrim + 1) throw new Exception("Trim history");
        // Verify the leading clip boundary.
        void CheckHead()
        {
            var video = Track(TrackMedia.Video).Blocks.First();
            var audio = Track(TrackMedia.Audio).Blocks.First();
            if (!video.Start.Equals(new Rational(1001, 7500)) || !audio.Start.Equals(video.Start) ||
                !video.End.Equals(initial[0].End) || !audio.End.Equals(sounds[0].End) ||
                !video.Video!.Value.MediaIn.Equals(video.Start) || Math.Abs(audio.Audio!.MediaIn - 1001d / 7500) > 1e-9)
                throw new Exception($"Head sync {video.Start.Numerator}/{video.Start.Denominator} {video.Video} {audio.Audio}");
        }
        CheckHead();
        EditHistory.Undo();
        Validate(0);
        EditHistory.Redo();
        CheckHead();
        session.PlanTrim(seq, ids[0], true).Apply(session, 0);
        Validate(0);
        var tail = session.PlanTrim(seq, ids[0], false);
        if (tail.Latest != 14 || tail.Earliest != 1) throw new Exception($"Tail range {tail.Latest}");
        tail.Apply(session, 9);
        foreach (var type in new[] { TrackMedia.Video, TrackMedia.Audio })
            if (!Track(type).Blocks.First().End.Equals(new Rational(3003, 10000))) throw new Exception("Tail trim");
        var extend = session.PlanTrim(seq, ids[0], false);
        if (extend.Latest != 14) throw new Exception($"Cannot extend {extend.Latest}");
        extend.Apply(session, 14);
        Validate(0);
        var pair = session.PlanTrim(seq, ids[0], true);
        session.CommitTrim([pair.Moving[0]], true, 3, []);
        var independent = session.PlanTrim(seq, pair.Moving[1].Id, true);
        if (independent.Moving.Count != 1) throw new Exception("Independent linked edges");
        independent.Apply(session, 2);
        EditHistory.Undo();
        EditHistory.Undo();
        Validate(0);
        session.ClipCommand(seq, [ids[0]], EditOperation.SetClipsSpeed, speed: 2);
        session.PlanTrim(seq, ids[0], true).Apply(session, 2);
        EditHistory.Undo();
        EditHistory.Undo();
        Validate(0);
        EditHistory.Clear();
        Console.WriteLine("PASS: track switches, mute output, exact targeted split, bidirectional links and redo");
    }
}
