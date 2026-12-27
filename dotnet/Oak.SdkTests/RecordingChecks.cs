using Oak.Application;
using Quercus;

internal static class RecordingChecks
{
    // The caller supplies an isolated ALSA config pointing at the virtual sink.
    /// <summary>Exercise recording into the test sequence.</summary>
    internal static void Run(string path)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(path) ||
            Environment.GetEnvironmentVariable("ALSA_CONFIG_PATH") != Path.Combine(Path.GetDirectoryName(path)!, "asound.conf") ||
            Environment.GetEnvironmentVariable("PIPEWIRE_REMOTE") != "pipewire-0" ||
            Environment.GetEnvironmentVariable("PIPEWIRE_PROPS") != "{ stream.capture.sink = true target.object = oak-test }" ||
            Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") != "private" ||
            Environment.GetEnvironmentVariable("PIPEWIRE_RUNTIME_DIR") != Path.GetDirectoryName(path) ||
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "asound.conf")).Trim() != "pcm.!default { type pipewire }")
            throw new InvalidOperationException("Private test bus required");
        using var stop = new CancellationTokenSource(1800);
        var take = Recording.Start(path, "", stop.Token, default).GetAwaiter().GetResult();
        if (take.Samples < take.Rate / 2 || new FileInfo(path).Length != 44 + take.Samples * 2)
            throw new Exception("Short take");
        using var session = EditorSession.Create();
        var seq = session.CreateSequence("Recording", 64, 32, new(30000, 1001));
        var track = session.AddTrack(TrackMedia.Audio);
        // Read the recorded clips after capture.
        TimelineBlock[] Clips() => session.Tracks(seq).Single(t => t.Id == track).Blocks.Where(b => b.IsClip).ToArray();
        session.PlaceRecording(seq, track, 7, take);
        var clip = Clips().Single();
        if (FrameTime.Count(clip.Start, new(30000, 1001)) != 7 ||
            FrameTime.Count(clip.End, new(30000, 1001)) != 7 + take.Frames(new(30000, 1001)))
            throw new Exception("Wrong interval");
        try { session.PlaceRecording(seq, track, 7, take); throw new Exception("Overwrote take"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        if (Clips().Length != 0 || !File.Exists(path)) throw new Exception("Recording undo");
        EditHistory.Redo();
        if (Clips().Length != 1) throw new Exception("Recording redo");
        Console.WriteLine("RECORDING_OK");
    }
}
