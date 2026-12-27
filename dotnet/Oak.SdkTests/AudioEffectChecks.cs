using Quercus;

internal static class AudioEffectChecks
{
    /// <summary>Exercise audio effects on a legacy project.</summary>
    internal static void Legacy(string file)
    {
        using var editor = EditorSession.Create();
        var footage = editor.Import(file);
        var seq = editor.CreateSequence("Legacy", 64, 32, new(30, 1));
        editor.SelectSequence(seq);
        editor.PlaceLinked(footage, 0, 29);
        var track = editor.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Count > 0);
        // Read the first clip's audio chain after loading the legacy fixture.
        AudioChain Read() => editor.AudioEffects(seq, track.Blocks[0].Id);
        if (Read().GainAutomationAvailable) throw new Exception("Expected pre-gain SDK");
        try { editor.SetClipGain(Read(), .25); throw new Exception("Unknown automation"); }
        catch (NotSupportedException) { }
        try { editor.ClipGainKey(Read(), new(0, 1), .25); throw new Exception("Unknown keys"); }
        catch (NotSupportedException) { }
        editor.AppendAudio(Read(), "org.olivevideoeditor.Olive.volume");
        editor.SetAudioValue(Read(), 0, "volume_in", .25);
        if (Read().Effects.Single().Values["volume_in"] != .25) throw new Exception("Legacy effects");
        Console.WriteLine("LEGACY_GAIN_OK");
    }

    /// <summary>Verify audio routing across sequence boundaries.</summary>
    internal static void CrossSequence(string path)
    {
        using var editor = EditorSession.Create();
        ulong footage = editor.Import(path);
        ulong seq = editor.CreateSequence("Route", 64, 32, new(30, 1));
        editor.SelectSequence(seq);
        editor.PlaceLinked(footage, 0, 29);
        var target = editor.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Count > 0);
        // Inspect the destination clip's audio chain after transfer.
        AudioChain Read() => editor.AudioEffects(seq, target.Blocks.Single().Id);
        editor.AppendAudio(Read(), AudioEffect.Ducking);
        ulong foreign = editor.CreateSequence("Other sequence", 64, 32, new(30, 1));
        editor.SelectSequence(seq);
        ulong external = editor.Tracks(foreign).First(t => t.Media == TrackMedia.Audio).Id;
        long created = EditHistory.Position;
        try { editor.SetSidechain(Read(), 0, external); throw new Exception("Cross-sequence source"); }
        catch (ArgumentException) { }
        if (EditHistory.Position != created || Read().Effects.Single().SidechainTrack != null)
            throw new Exception("Rejected cross-sequence edit changed routing or history");
    }

    /// <summary>Exercise audio effect ordering and processing.</summary>
    public static void Run(EditorSession editor, ulong seq)
    {
        var track = editor.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Count > 0);
        var clip = track.Blocks[0].Id;
        // Fetch the clip's current audio effect chain after each mutation.
        AudioChain Read() => editor.AudioEffects(seq, clip);
        // Measure the strongest sample.
        float Peak() => editor.MixAsync(seq, 0, 4800).GetAwaiter().GetResult().Max();
        // Require invalid audio operations to fail.
        void Reject(Action edit)
        {
            long position = EditHistory.Position;
            try { edit(); throw new Exception("Invalid audio automation accepted"); }
            catch (ArgumentException) { }
            if (EditHistory.Position != position) throw new Exception("Rejected automation created undo history");
        }
        Reject(() => editor.ClipGainKey(Read(), new(0, 1), null));
        Reject(() => editor.ClipGainKey(Read(), new(0, 1), 1, (CurveMode)99));
        Reject(() => editor.AudioKey(Read(), -1, new(0, 1), 1));
        Reject(() => editor.SetClipGain(Read(), -1));
        Reject(() => editor.SetClipPan(Read(), double.PositiveInfinity));
        Reject(() => editor.SetClipPan(Read(), 1.01));
        float dry = Peak();
        if (!float.IsFinite(dry) || dry < .01f) throw new Exception("Missing dry signal");
        // Compare the observed processing result.
        void Expect(double fraction)
        {
            double ratio = Peak() / dry;
            if (!double.IsFinite(ratio) || Math.Abs(ratio - fraction) > .001)
                throw new Exception($"Unexpected audio gain {ratio}, expected {fraction}");
        }
        long before = EditHistory.Position;
        editor.SetClipGain(Read(), .5);
        Expect(.5);
        editor.ClipGainKey(Read(), new(0, 1), .25, CurveMode.Hold);
        Expect(.25);
        try { editor.SetClipGain(Read(), 1); throw new Exception("Static gain changed under keys"); }
        catch (InvalidOperationException) {}
        editor.ClipGainKey(Read(), new(0, 1), null);
        Expect(.5);
        editor.SetClipPan(Read(), -1);
        var left = editor.MixAsync(seq, 0, 4800).GetAwaiter().GetResult();
        if (left.Max() < .01f || left.Where((_, i) => i % 2 == 1).Any(v => Math.Abs(v) > .00001f))
            throw new Exception("Clip pan");
        EditHistory.Undo();
        editor.SetClipFades(Read(), new(1, 2), new(0, 1));
        float attack = Peak() / dry;
        if (!float.IsFinite(attack) || attack is < .08f or > .11f) throw new Exception($"Clip fade {attack}");
        editor.SetClipFades(Read(), new(0, 1), new(1, 2));
        float tail = editor.MixAsync(seq, 41600, 4800).GetAwaiter().GetResult().Max() / dry;
        if (!float.IsFinite(tail) || tail is < .08f or > .11f) throw new Exception($"Clip tail {tail}");
        while (EditHistory.Position > before) EditHistory.Undo();
        Expect(1);
        var other = editor.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Index == 1);
        editor.PlaceAudio(track.Blocks[0].FootageId!.Value, 1, 0, 29);
        editor.SetClipPan(Read(), -1);
        // Inspect the effect chain on the sidechain trigger clip.
        AudioChain Trigger() => editor.AudioEffects(seq, editor.Tracks(seq).Single(t => t.Id == other.Id).Blocks.Single().Id);
        editor.SetClipPan(Trigger(), 1);
        editor.AppendAudio(Read(), AudioEffect.Ducking);
        editor.SetAudioValue(Read(), 0, "threshold_db", -60);
        // Measure peak amplitude on the left channel.
        float LeftPeak() => editor.MixAsync(seq, 0, 24000).GetAwaiter().GetResult()
            .Skip(38400).Where((_, i) => i % 2 == 0).Max();
        var untriggered = LeftPeak();
        long routeStart = EditHistory.Position;
        try { editor.SetSidechain(Read(), 0, track.Id); throw new Exception("Self sidechain"); }
        catch (ArgumentException) { }
        try { editor.SetSidechain(Read(), 0, 0); throw new Exception("Zero sidechain"); }
        catch (ArgumentException) { }
        try { editor.SetSidechain(Read(), 0, editor.Tracks(seq).First(t => t.Media == TrackMedia.Video).Id);
            throw new Exception("Video sidechain"); }
        catch (ArgumentException) { }
        if (EditHistory.Position != routeStart) throw new Exception("Rejected route changed history");
        editor.SetSidechain(Read(), 0, other.Id);
        editor.SetSidechain(Read(), 0, other.Id);
        if (Read().Effects.Single().SidechainTrack != other.Id || EditHistory.Position != routeStart + 1)
            throw new Exception("Sidechain selection");
        var ducked = LeftPeak();
        if (!float.IsFinite(ducked) || !float.IsFinite(untriggered) || ducked <= 0 || ducked >= .6 * untriggered)
            throw new Exception($"Sidechain mix {untriggered} -> {ducked}");
        var routeFolder = Directory.CreateTempSubdirectory();
        try
        {
            string routeFile = Path.Combine(routeFolder.FullName, "侧链.ove");
            editor.Save(routeFile);
            using var reopened = EditorSession.Open(routeFile);
            ulong savedSeq = reopened.VideoSequences().Single().Id;
            var tracks = reopened.Tracks(savedSeq).Where(t => t.Media == TrackMedia.Audio).ToArray();
            var target = tracks.Single(t => t.Index == 0).Blocks.Single();
            var trigger = tracks.Single(t => t.Index == 1);
            if (reopened.AudioEffects(savedSeq, target.Id).Effects.Single().SidechainTrack != trigger.Id)
                throw new Exception("Missing saved sidechain");
        }
        finally { routeFolder.Delete(true); }
        editor.SetSidechain(Read(), 0, null);
        if (Read().Effects.Single().SidechainTrack != null) throw new Exception("Failed to clear route");
        EditHistory.Undo();
        if (Read().Effects.Single().SidechainTrack != other.Id) throw new Exception("Sidechain undo");
        while (EditHistory.Position > before) EditHistory.Undo();
        Expect(1);
        var stale = Read();
        const string volume = "org.olivevideoeditor.Olive.volume";
        editor.AppendAudio(stale, volume);
        try { editor.AppendAudio(stale, volume); throw new Exception("Stale chain"); }
        catch (InvalidOperationException) {}
        // Undo followed by a different edit can reuse the very same history index.
        // An old inspector must not be allowed to remove the replacement effect.
        // Create different states for comparison.
        void Diverge(Action first, Action replacement)
        {
            long start = EditHistory.Position;
            first();
            if (EditHistory.Position != start + 1) throw new Exception("Expected one audio edit");
            var previous = Read();
            EditHistory.Undo();
            replacement();
            if (EditHistory.Position != start + 1) throw new Exception("Expected a reused history index");
            try { editor.RemoveAudio(previous, 0); throw new Exception("Removed replacement effect"); }
            catch (InvalidOperationException) {}
            if (EditHistory.Position != start + 1) throw new Exception("Rejected edit changed history");
            EditHistory.Undo();
            if (EditHistory.Position != start) throw new Exception("Unexpected branch undo");
        }
        const string pan = "org.olivevideoeditor.Olive.pan";
        // Muting advances history without changing the effect chain.
        // Silence the chosen test input.
        void Mute() => editor.SetTrack(track.Id, TrackSwitch.Muted, true);
        Diverge(() => editor.AppendAudio(Read(), pan), Mute);
        Diverge(() => editor.AppendAudio(Read(), pan), () => editor.AppendAudio(Read(), volume));
        Diverge(() => editor.EnableAudio(Read(), 0, false), Mute);
        Diverge(() => editor.SetAudioValue(Read(), 0, "volume_in", .2), () => editor.SetAudioValue(Read(), 0, "volume_in", .6));
        Diverge(() => editor.AudioKey(Read(), 0, new(0, 1), .2), () => editor.AudioKey(Read(), 0, new(0, 1), .8));
        Diverge(() => editor.SetClipGain(Read(), .6), Mute);
        Diverge(() => editor.SetClipPan(Read(), -.5), Mute);
        Diverge(() => editor.SetClipFades(Read(), new(1, 2), new(0, 1)), Mute);
        Diverge(() => editor.SetClipFades(Read(), new(0, 1), new(1, 2)), Mute);
        Diverge(() => editor.ClipGainKey(Read(), new(0, 1), .8), Mute);
        Expect(1);
        editor.EnableAudio(Read(), 0, true);
        try { editor.AppendAudio(Read(), "unknown"); throw new Exception("Unknown effect"); }
        catch (ArgumentException) {}
        try { editor.AudioKey(Read(), 0, new(0, 1), .75, (CurveMode)99); throw new Exception("Unknown curve"); }
        catch (ArgumentOutOfRangeException) {}
        if (EditHistory.Position != before + 1) throw new Exception("Unexpected audio edit");
        editor.SetAudioValue(Read(), 0, "volume_in", .25);
        Expect(.25);
        editor.EnableAudio(Read(), 0, false);
        Expect(1);
        EditHistory.Undo();
        Expect(.25);
        editor.SetTrack(track.Id, TrackSwitch.Locked, true);
        try { editor.RemoveAudio(Read(), 0); throw new Exception("Locked edit"); }
        catch (InvalidOperationException) {}
        EditHistory.Undo();
        editor.AudioKey(Read(), 0, new(0, 1), .5, CurveMode.Hold);
        editor.AudioKey(Read(), 0, new(1, 2), .75);
        Expect(.5);
        try { editor.SetAudioValue(Read(), 0, "volume_in", .8); throw new Exception("Ignored automation"); }
        catch (InvalidOperationException) {}
        editor.AppendAudio(Read(), pan);
        editor.MoveAudio(Read(), 0, 1);
        var lane = Read().Effects[1].Keys;
        if (lane.Count != 2 || lane[0].Mode != CurveMode.Hold || lane[1].Value != "0.75")
            throw new Exception("Automation after reorder");
        Expect(.5);
        EditHistory.Undo();
        if (!lane.SequenceEqual(Read().Effects[0].Keys)) throw new Exception("Lost lane");
        editor.RemoveAudio(Read(), 1);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "audio.ove");
            editor.SetClipGain(Read(), .375);
            editor.SetClipPan(Read(), .25);
            editor.SetClipFades(Read(), new(1, 10), new(1, 5));
            editor.ClipGainKey(Read(), new(1, 3), .625, CurveMode.Bezier);
            var gainLane = Read().GainKeys;
            editor.Save(path);
            using var reopened = EditorSession.Open(path);
            var s = reopened.VideoSequences().Single().Id;
            var id = reopened.Tracks(s).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Count > 0).Blocks[0].Id;
            var mix = reopened.AudioEffects(s, id);
            if (mix.Gain != .375 || mix.Pan != .25 || !mix.FadeIn.Equals(new Rational(1, 10)) ||
                !mix.FadeOut.Equals(new Rational(1, 5)) || gainLane.Count != 1 || !gainLane.SequenceEqual(mix.GainKeys))
                throw new Exception("Lost clip audio settings");
            var saved = mix.Effects.Single();
            if (saved.Values["volume_in"] != .25 || !lane.SequenceEqual(saved.Keys))
                throw new Exception("Audio value lost");
        }
        finally { folder.Delete(true); }
        for (int i = 0; i < 4; i++) EditHistory.Undo();
        editor.AudioKey(Read(), 0, new(2, 4), .125, CurveMode.Bezier);
        if (Read().Effects.Single().Keys.Count != 2) throw new Exception("Duplicate audio keys");
        editor.AudioKey(Read(), 0, new(2, 4), null);
        editor.AudioKey(Read(), 0, new(0, 2), null);
        Expect(.25);
        try { editor.AudioKey(Read(), 0, new(1, 2), null); throw new Exception("Removed missing key"); }
        catch (ArgumentException) {}
        editor.RemoveAudio(Read(), 0);
        Expect(1);
        foreach (var type in AudioChain.Types)
        {
            editor.AppendAudio(Read(), type);
            foreach (var control in AudioChain.Controls(type))
            {
                if (Read().Effects.Single().Values[control.Id] != control.Default) throw new Exception(control.Id);
                editor.SetAudioValue(Read(), 0, control.Id, control.Minimum);
                if (Read().Effects.Single().Values[control.Id] != control.Minimum) throw new Exception(control.Id);
            }
            editor.RemoveAudio(Read(), 0);
        }
        while (EditHistory.Position > before) EditHistory.Undo();
        if (Read().Effects.Count != 0) throw new Exception("Audio undo");
        Console.WriteLine("AUDIO_EFFECTS_OK");
    }
}
