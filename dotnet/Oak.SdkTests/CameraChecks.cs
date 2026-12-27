using Quercus;

internal static partial class CameraChecks
{
    /// <summary>Exercise creation and switching of camera sources.</summary>
    public static void Run(string first, string second)
    {
        using var session = EditorSession.Create();
        ulong a = session.Import(first), b = session.Import(second);
        ulong host = session.CreateSequence("Program", 64, 32, new(30, 1));
        var time = new Rational(1, 30);
        session.PlaceVideo(a, 0, 0, 2, sourceStart: 1);
        var trimmed = session.Tracks(host).SelectMany(t => t.Blocks).Single();
        if (trimmed.Start.Numerator != 0 || trimmed.Video is not { } cutSource ||
            !cutSource.MediaIn.Equals(time) || cutSource.Path != Path.GetFullPath(first))
            throw new Exception($"Trimmed source offset {trimmed.Video}");
        EditHistory.Undo();
        if (session.CameraAt(host, time) != null) throw new Exception("Phantom camera");
        long before = EditHistory.Position;
        foreach (var invalid in new Rational[] { new(-1, 1), default })
        {
            try { session.CameraAt(host, invalid); throw new Exception("Invalid camera time"); }
            catch (ArgumentException) { }
        }
        try { session.SwitchAngle(host, time, 0, true); throw new Exception("Missing camera accepted"); }
        catch (InvalidOperationException) { }
        try { session.CreateMulticam(host, [a], "Solo"); throw new Exception("Single camera"); }
        catch (ArgumentException) { }
        try { session.CreateMulticam(host, [a, a], "Duplicate"); throw new Exception("Duplicate camera"); }
        catch (ArgumentException) { }
        var clip = session.CreateMulticam(host, [a, b], "机位");
        try { session.CreateMulticam(host, [a, b], "Reuse"); throw new Exception("Nonempty host"); }
        catch (InvalidOperationException) { }
        var state = session.CameraAt(host, time) ?? throw new Exception("Missing multicam");
        if (state.Clip != clip || state.Current != 0 || state.Angles.Count != 2 ||
            state.Rows * state.Columns < 2 || EditHistory.Position != before + 1)
            throw new Exception("Wrong camera state or history");
        // Identify the camera from its test signal.
        static int Code(Task<DisplayFrame> render) =>
            (int)Math.Round(render.GetAwaiter().GetResult().Pixels.Span[0] * 1023);
        // Sample the rendered red channel.
        int Red(ulong id) => Code(session.RenderAsync(id, time, 64, 32));
        int left = Red(a), right = Red(b);
        var thumb = session.ThumbnailAsync(cutSource.Footage, cutSource.MediaIn, 64, 32).GetAwaiter().GetResult();
        int atStart = Code(session.ThumbnailAsync(a, new(0, 1), 64, 32));
        int atCut = (int)Math.Round(thumb.Pixels.Span[0] * 1023);
        if (thumb.IsPq || atStart >= atCut || Red(a) != left)
            throw new Exception($"SDR thumbnail or viewer changed {atStart} {atCut} {left}");
        try { session.ThumbnailAsync(a, time, 1, 513); throw new Exception("Tall thumbnail"); }
        catch (ArgumentOutOfRangeException) { }
        try { session.ThumbnailAsync(a, time, 64, 32, new(true)); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException) { }
        if (left <= 0 || right <= 0 || left == right || Red(host) != left ||
            Code(session.RenderAngleAsync(state, state.Angles[0], time, 64, 32)) != left ||
            Code(session.RenderAngleAsync(state, state.Angles[1], time, 64, 32)) != right)
            throw new Exception("Wrong angle frames");
        var sourceSeq = session.VideoSequences().Single(s => s.Id == state.SourceSequence);
        var sourceTrack = state.Angles[0].Track;
        if (session.SplitTargets(sourceSeq.Id, new HashSet<ulong> { sourceTrack }, 1) != 1 ||
            session.Tracks(sourceSeq.Id).Single(t => t.Id == sourceTrack).Blocks.Count != 2 ||
            Code(session.RenderAngleAsync(state, state.Angles[0], time, 64, 32)) != left || Red(host) != left)
            throw new Exception("Cannot edit a camera source");
        if (sourceSeq.Width != 64 || sourceSeq.Height != 32 || !sourceSeq.FrameRate.Equals(new Rational(30, 1)))
            throw new Exception("Camera source format");
        EditHistory.Undo();
        session.SwitchAngle(host, time, 0, false);
        if (EditHistory.Position != before + 1) throw new Exception("Same-angle edit added history");
        foreach (int index in new[] { -1, 2 })
        {
            try { session.SwitchAngle(host, time, index, false); throw new Exception("Invalid angle"); }
            catch (ArgumentOutOfRangeException) { }
        }
        session.SwitchAngle(host, time, 1, false);
        if (session.CameraAt(host, time)?.Current != 1 || Red(host) != right)
            throw new Exception("Switch did not update program");
        EditHistory.Undo();
        if (session.CameraAt(host, time)?.Current != 0 || Red(host) != left) throw new Exception("Switch undo");
        session.SwitchAngle(host, time, 1, true);
        if (session.CameraAt(host, time)?.Current != 1 || session.CameraAt(host, new(0, 1))?.Current != 0 ||
            Red(host) != right || session.Tracks(host).Sum(t => t.Blocks.Count) != 2)
            throw new Exception("Multicam cut");
        EditHistory.Undo();
        if (session.Tracks(host).Sum(t => t.Blocks.Count) != 1 ||
            session.CameraAt(host, time)?.Current != 0 || Red(host) != left)
            throw new Exception("Cut undo");
        EditHistory.Redo();
        if (session.Tracks(host).Sum(t => t.Blocks.Count) != 2 ||
            session.CameraAt(host, time)?.Current != 1 ||
            session.CameraAt(host, new(0, 1))?.Current != 0 || Red(host) != right)
            throw new Exception("Cut redo");
        EditHistory.Undo();
        EditHistory.Undo();
        if (session.VideoSequences().Count != 1 || session.Tracks(host).Any(t => t.Blocks.Count > 0) ||
            EditHistory.Position != before) throw new Exception("Creation undo");
        EditHistory.Redo();
        if (session.CameraAt(host, time)?.Current != 0 || Red(host) != left) throw new Exception("Creation redo");
        using var restored = EditorSession.RestoreOve(session.CaptureOve());
        var program = restored.VideoSequences().Single(s => s.Name == "Program");
        if (restored.CameraAt(program.Id, time)?.Angles.Count != 2 ||
            Code(restored.RenderAsync(program.Id, time, 64, 32)) != left)
            throw new Exception("Restored multicam");
        var restoredCamera = restored.CameraAt(program.Id, time)!;
        if (restored.SplitTargets(restoredCamera.SourceSequence, new HashSet<ulong> { restoredCamera.Angles[1].Track }, 1) != 1 ||
            Code(restored.RenderAngleAsync(restoredCamera, restoredCamera.Angles[1], time, 64, 32)) != right)
            throw new Exception("Reopened angle split");
        var blocks = restored.Tracks(restoredCamera.SourceSequence)
            .Single(t => t.Id == restoredCamera.Angles[1].Track).Blocks;
        if (blocks.Count != 2 || !blocks[1].Start.Equals(time))
            throw new Exception("Reopened source did not split at frame one");
        EditHistory.Clear();
        Console.WriteLine($"PASS: multicam creation, cut, switch, undo/redo, restore and track codes {left}/{right}");
    }

    /// <summary>Check that audio follows camera changes.</summary>
    public static void AudioFollow(string left, string right)
    {
        using var session = EditorSession.Create();
        ulong a = session.Import(left), b = session.Import(right);
        ulong host = session.CreateSequence("AFV", 64, 32, new(30, 1));
        session.CreateMulticam(host, [a, b], "Cameras");
        // Count waveform cycles to distinguish the sources.
        int Cycles(long start)
        {
            var audio = session.MixAsync(host, start, 4800).GetAwaiter().GetResult();
            int cycles = 0;
            for (int i = 2; i < audio.Length; i += 2)
                if (audio[i - 2] <= 0 && audio[i] > 0) cycles++;
            return cycles;
        }
        // Compare audio frequencies before and after the switch.
        void Check(int front, int back)
        {
            int early = Cycles(4800), late = Cycles(33600);
            Console.WriteLine($"AFV cycles {early}/{late} expected {front}/{back}");
            if (Math.Abs(early - front) > 1 || Math.Abs(late - back) > 1)
                throw new Exception("Wrong camera audio across edit");
        }
        Check(44, 44);
        session.SwitchAngle(host, new(1, 2), 1, true);
        Check(44, 88);
        EditHistory.Undo();
        Check(44, 44);
        EditHistory.Redo();
        Check(44, 88);
        EditHistory.Clear();
    }
}
