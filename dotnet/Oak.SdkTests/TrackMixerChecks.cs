using Quercus;

internal static class TrackMixerChecks
{
    /// <summary>Exercise track gain and routing through the mix.</summary>
    internal static void Run(string file)
    {
        using var editor = EditorSession.Create();
        var source = editor.Import(file);
        var seq = editor.CreateSequence("Track mixer", 64, 32, new(30, 1));
        editor.SelectSequence(seq);
        editor.PlaceLinked(source, 0, 29);
        // Resolve the fixture audio lane.
        TimelineTrack Audio(int index) => editor.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Index == index);
        var track = Audio(0).Id;
        var trigger = Audio(1).Id;
        var clip = Audio(0).Blocks.Single().Id;
        // Inspect the track effect chain after each mixer change.
        TrackAudioChain Read() => editor.TrackAudioEffects(seq, track);
        // Commit pending mixer edits.
        void Commit(params TrackAudioEdit[] edits) => editor.CommitTrackAudioEffects([new TrackAudioChanges(Read(), edits)]);
        // Measure maximum signal amplitude.
        float Peak() => editor.MixAsync(seq, 0, 4800).GetAwaiter().GetResult().Max();
        var dry = Peak();
        if (!float.IsFinite(dry) || dry < .01f) throw new Exception("Missing test tone");
        // Compare the measured level against the expected gain.
        void ExpectGain(double expected)
        {
            double actual = Peak() / dry;
            if (!double.IsFinite(actual) || Math.Abs(actual - expected) > .002)
                throw new Exception($"Audio gain {actual} expected {expected}");
        }

        var measured = editor.MeasureLoudness(seq) ?? throw new Exception("Missing loudness");
        if (!measured.IsFinite) throw new Exception("Invalid loudness");
        long start = EditHistory.Position;
        double target = measured.IntegratedLufs > -25 ? -30 : -20;
        var master = editor.NormalizeSequenceLoudness(seq, target, -1);
        if (!master.Applied || EditHistory.Position != start + 1) throw new Exception("Master normalization history");
        ExpectGain(master.LinearGain);
        EditHistory.Undo();
        ExpectGain(1);
        var single = editor.NormalizeClipLoudness(seq, clip, -6, -6);
        if (!single.Applied || !single.PeakClamped || EditHistory.Position != start + 1 ||
            single.MeasuredPeakDbfs + single.GainDb > -5.99 ||
            Math.Abs(single.LinearGain - Math.Min(4, Math.Pow(10, (-6 - single.MeasuredPeakDbfs) / 20))) > .001)
            throw new Exception($"Clip true peak protection {single}");
        ExpectGain(single.LinearGain);
        EditHistory.Undo();
        ExpectGain(1);
        Console.WriteLine("LOUDNESS_MIX_OK");

        Commit(new TrackAudioEdit.Add("org.olivevideoeditor.Olive.volume"),
            new TrackAudioEdit.SetParameter(0, "volume_in", .25));
        if (Read().Effects.Single().Values["volume_in"] != .25 || EditHistory.Position != start + 1)
            throw new Exception("Track parameter group");
        ExpectGain(.25);
        Commit(new TrackAudioEdit.SetEnabled(0, false));
        ExpectGain(1);
        EditHistory.Undo();
        ExpectGain(.25);
        Commit(new TrackAudioEdit.Remove(0));
        if (Read().Effects.Count != 0) throw new Exception("Remove track effect");
        ExpectGain(1);
        EditHistory.Undo();
        ExpectGain(.25);
        EditHistory.Undo();
        ExpectGain(1);

        // Put the trigger on the right only so its signal cannot hide a
        // failure to attenuate the program track on the left.
        editor.PlaceAudio(source, 1, 0, 29);
        editor.SetClipPan(editor.AudioEffects(seq, clip), -1);
        editor.SetClipPan(editor.AudioEffects(seq, Audio(1).Blocks.Single().Id), 1);
        Commit(new TrackAudioEdit.Add(AudioEffect.Ducking),
            new TrackAudioEdit.SetParameter(0, "threshold_db", -60));
        // Measure left-channel peak independently.
        float LeftPeak() => editor.MixAsync(seq, 0, 24000).GetAwaiter().GetResult()
            .Skip(38400).Where((_, i) => i % 2 == 0).Max();
        float baseline = LeftPeak();
        long beforeRoute = EditHistory.Position;
        try
        {
            Commit(new TrackAudioEdit.SetEnabled(0, false), new TrackAudioEdit.SetSidechain(0, track));
            throw new Exception("Self sidechain accepted");
        }
        catch (ArgumentException) { }
        if (!Read().Effects.Single().Enabled || EditHistory.Position != beforeRoute)
            throw new Exception("Rejected track group was partially applied");
        Commit(new TrackAudioEdit.SetSidechain(0, trigger));
        var ducked = LeftPeak();
        if (Read().Effects.Single().SidechainTrack != trigger || EditHistory.Position != beforeRoute + 1 ||
            !float.IsFinite(baseline) || !float.IsFinite(ducked) || ducked <= 0 || ducked >= baseline * .6)
            throw new Exception($"Track sidechain mix {baseline} -> {ducked}");
        EditHistory.Undo();
        if (Read().Effects.Single().SidechainTrack != null || Math.Abs(LeftPeak() - baseline) > .001)
            throw new Exception("Track sidechain undo");
        EditHistory.Redo();
        if (Read().Effects.Single().SidechainTrack != trigger || Math.Abs(LeftPeak() - ducked) > .001)
            throw new Exception("Track sidechain redo");
        Console.WriteLine("TRACK_MIX_OK");
    }
}
