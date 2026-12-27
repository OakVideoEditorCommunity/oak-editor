using Quercus;


internal static class TrackAudioSessionTests
{
    private const string Prefix = "org.olivevideoeditor.Olive.";

    /// <summary>Exercise track audio effects through the editor session.</summary>
    public static void Run()
    {
        using var session = EditorSession.Create();
        try { RoundTripSidechainLocksAndRollback(session); }
        finally { EditHistory.Clear(); }
    }

    /// <summary>Check persistence, lock enforcement and rollback for sidechain routing.</summary>
    private static void RoundTripSidechainLocksAndRollback(EditorSession session)
    {
        ulong sequence = session.CreateSequence("Track audio", 64, 64, new Rational(30, 1));
        session.SelectSequence(sequence);
        var audio = session.Tracks(sequence).Where(t => t.Media == TrackMedia.Audio).OrderBy(t => t.Index).ToArray();
        if (audio.Length < 2)
        {
            session.AddTrack(TrackMedia.Audio);
            audio = session.Tracks(sequence).Where(t => t.Media == TrackMedia.Audio).OrderBy(t => t.Index).ToArray();
        }
        if (audio.Length < 2) throw new Exception("Two audio tracks are required");
        ulong a1 = audio[0].Id, a2 = audio[1].Id;
        // Read the current track effect chain.
        TrackAudioChain Chain(ulong track) => session.TrackAudioEffects(sequence, track);
        Equal(0, Chain(a1).Effects.Count, "Initial A1 chain");
        Equal(0, Chain(a2).Effects.Count, "Initial A2 chain");

        long initialHistory = EditHistory.Position;
        session.CommitTrackAudioEffects([new(Chain(a1), []), new(Chain(a2), [])]);
        Equal(initialHistory, EditHistory.Position, "Empty commit history");

        session.CommitTrackAudioEffects(
        [
            new(Chain(a1),
            [
                new TrackAudioEdit.Add(Prefix + "volume"),
                new TrackAudioEdit.SetParameter(0, "volume_in", .75)
            ]),
            new(Chain(a2),
            [
                new TrackAudioEdit.Add(Prefix + "eq"),
                new TrackAudioEdit.SetParameter(0, "low_gain_db", -6),
                new TrackAudioEdit.Add(AudioEffect.Ducking),
                new TrackAudioEdit.SetParameter(1, "threshold_db", -28),
                new TrackAudioEdit.SetParameter(1, "amount_db", -15),
                new TrackAudioEdit.SetSidechain(1, a1)
            ])
        ]);
        Equal(initialHistory + 1, EditHistory.Position, "Multi-track commit is one history entry");
        Equal(1, Chain(a1).Effects.Count, "A1 effect count");
        Equal(Prefix + "volume", Chain(a1).Effects[0].Type, "A1 Volume");
        Equal(.75, Chain(a1).Effects[0].Values["volume_in"], "A1 gain");
        Equal(2, Chain(a2).Effects.Count, "A2 effect count");
        Equal(-6d, Chain(a2).Effects[0].Values["low_gain_db"], "A2 EQ");
        Equal(AudioEffect.Ducking, Chain(a2).Effects[1].Type, "A2 Ducking");
        Equal<ulong?>(a1, Chain(a2).Effects[1].SidechainTrack, "Explicit Ducking source");

        EditHistory.Undo();
        Equal(0, Chain(a1).Effects.Count, "Undo A1");
        Equal(0, Chain(a2).Effects.Count, "Undo A2");
        EditHistory.Redo();
        Equal(.75, Chain(a1).Effects[0].Values["volume_in"], "Redo A1");
        Equal<ulong?>(a1, Chain(a2).Effects[1].SidechainTrack, "Redo Ducking route");

        session.CommitTrackAudioEffects(
        [
            new(Chain(a2),
            [
                new TrackAudioEdit.Remove(0),
                new TrackAudioEdit.SetEnabled(0, false),
                new TrackAudioEdit.SetSidechain(0, null)
            ])
        ]);
        Equal(1, Chain(a2).Effects.Count, "EQ removal");
        Equal(false, Chain(a2).Effects[0].Enabled, "Ducking bypass");
        Equal<ulong?>(null, Chain(a2).Effects[0].SidechainTrack, "Automatic Ducking route");

        session.SetTrack(a2, TrackSwitch.Locked, true);
        long lockedHistory = EditHistory.Position;
        Throws<InvalidOperationException>(() => session.CommitTrackAudioEffects(
        [
            new(Chain(a1), [new TrackAudioEdit.SetEnabled(0, false)]),
            new(Chain(a2), [new TrackAudioEdit.SetEnabled(0, true)])
        ]), "Locked track commit was accepted");
        Equal(lockedHistory, EditHistory.Position, "Locked commit history");
        Equal(true, Chain(a1).Effects[0].Enabled, "Locked batch did not alter A1");
        Equal(false, Chain(a2).Effects[0].Enabled, "Locked batch did not alter A2");
        session.SetTrack(a2, TrackSwitch.Locked, false);

        long invalidHistory = EditHistory.Position;
        Throws<ArgumentOutOfRangeException>(() => session.CommitTrackAudioEffects(
        [
            new(Chain(a1), [new TrackAudioEdit.SetEnabled(0, false)]),
            new(Chain(a2), [new TrackAudioEdit.SetParameter(0, "threshold_db", double.NaN)])
        ]), "NaN track parameter was accepted");
        Equal(invalidHistory, EditHistory.Position, "Invalid batch history");
        Equal(true, Chain(a1).Effects[0].Enabled, "Invalid batch did not alter A1");

        Throws<ArgumentException>(() => session.CommitTrackAudioEffects(
            [new(Chain(a2), [new TrackAudioEdit.SetSidechain(0, a2)])]), "Self-sidechain was accepted");
        Equal(invalidHistory, EditHistory.Position, "Self-sidechain history");
        Equal<ulong?>(null, Chain(a2).Effects[0].SidechainTrack, "Self-sidechain rollback");
    }

    /// <summary>Compare the restored and expected chains.</summary>
    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message}: expected {expected}, got {actual}");
    }

    /// <summary>Require the expected mixer edit failure.</summary>
    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception(message);
    }
}
