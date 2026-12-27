using Oak.Application;
using Quercus;

internal static class BoundaryChecks
{
    /// <summary>Require the specified boundary failure.</summary>
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    /// <summary>Exercise native API boundary conditions.</summary>
    public static void Run(string fixture)
    {
        using var session = EditorSession.Create();
        EditHistory.Clear();
        long baseline = EditHistory.Position;
        EditHistory.Undo();
        EditHistory.Redo();
        if (EditHistory.Position != baseline || EditHistory.CanRedo || EditHistory.CanUndo) throw new Exception($"Empty history changed {EditHistory.Position} {EditHistory.Count} {EditHistory.CanUndo} {EditHistory.CanRedo}");
        Throws<ArgumentOutOfRangeException>(() => EditHistory.Name(EditHistory.Count));
        if (session.CurrentSequence != null) throw new Exception("Unexpected initial selection");
        Throws<ArgumentException>(() => session.SelectSequence(ulong.MaxValue));
        Throws<InvalidDataException>(() => session.FootagePath(ulong.MaxValue));
        Throws<ArgumentOutOfRangeException>(() => session.AddMarker(new(-1, 1), "bad"));
        Throws<ArgumentOutOfRangeException>(() => session.AddMarker(default, "bad"));
        using var subscription = session.Subscribe();
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try { subscription.Dispose(); }
            catch (Exception error) { failure = error; }
        });
        worker.Start();
        worker.Join();
        if (failure is not InvalidOperationException) throw new Exception("Subscription thread owner");
        subscription.Dispose();
        Throws<ArgumentException>(() => EditorSession.OpenLibraryProject("invalid?path", "id"));
        Throws<ArgumentException>(() => EditorSession.CloseLibraryCopy("invalid?path"));
        Throws<InvalidDataException>(() => EditorSession.ListLibraryCopy(fixture));
        Throws<OperationCanceledException>(() => EditorSession.ListLibraryCopy(fixture, new(true)));
        Throws<InvalidDataException>(() => new VideoDecoder(fixture + ".missing"));
        Throws<ArgumentOutOfRangeException>(() => new VideoDecoder(fixture, -1));
        Throws<IOException>(() => session.Save(Path.Combine(fixture, "unwritable.ove")));
        var video = session.Import(fixture);
        var host = session.CreateSequence("Clip bounds", 64, 32, new(30, 1), interlaced: true);
        if (!session.VideoSequences().Single().Interlaced) throw new Exception("Interlaced lost");
        foreach (var (start, end, offset) in new[] { (-1L, 1L, 0L), (2L, 2L, 0L), (0L, 1L, -1L) })
        {
            Throws<ArgumentOutOfRangeException>(() => session.EditSource(host, video, null, null, start, end - start, offset, false));
            Throws<ArgumentException>(() => session.PlaceLinked(video, start, end, offset));
            Throws<ArgumentException>(() => session.PlaceVideo(video, 0, start, end, offset));
            Throws<ArgumentException>(() => session.PlaceAudio(video, 0, start, end, offset));
        }
        foreach (var (start, count) in new[] { (-1L, 1), (0L, 0), (0L, 480001), (long.MaxValue, 2) })
            Throws<ArgumentOutOfRangeException>(() => session.MixAsync(video, start, count));
        Throws<OperationCanceledException>(() => session.MixAsync(video, 0, 1, new(true)));
        Throws<ArgumentException>(() => session.RenderAsync(video, default, 1, 1));
        Throws<ArgumentException>(() => session.RenderAsync(video, new(-1, 1), 1, 1));
        Throws<ArgumentException>(() => session.RenderAsync(ulong.MaxValue, new(0, 1), 1, 1));
        Throws<ArgumentOutOfRangeException>(() => session.RenderAsync(video, new(0, 1), 0, 1));
        Throws<ArgumentOutOfRangeException>(() => session.RenderAsync(video, new(0, 1), 1, 0));
        Throws<ArgumentException>(() => session.CameraAt(host, default));
        Throws<ArgumentException>(() => session.CameraAt(host, new(-1, 1)));
        Throws<InvalidOperationException>(() => session.SwitchAngle(host, new(0, 1), 1, false));
        Throws<ArgumentException>(() => session.CreateMulticam(host, [video], "One"));
        Throws<ArgumentException>(() => session.CreateMulticam(host, [video, video], "Duplicate"));
        Throws<ArgumentException>(() => session.CreateMulticam(host, [video, ulong.MaxValue], "Missing"));
        foreach (var (w, h, divider, quality) in new[] {
            (14, 720, 1, 20), (8194, 720, 1, 20), (1280, 12, 1, 20), (1280, 9000, 1, 20),
            (1281, 720, 1, 20), (1280, 721, 1, 20), (1280, 720, 3, 20),
            (1280, 720, 2, -1), (1280, 720, 4, 52) })
            Throws<ArgumentException>(() => EditorSession.ConfigureProxies(w, h, divider, quality, true));
        Throws<InvalidOperationException>(() => session.PasteTimeline(host, 0, false));
        Throws<InvalidOperationException>(() => session.EditSource(host, video, null, null, 0, 1, 0, false));
        Throws<InvalidOperationException>(() => session.EditSource(host, video, ulong.MaxValue, null, 0, 1, 0, true));
        Throws<ArgumentOutOfRangeException>(() => session.DeleteRange(host, -1, 2, false));
        Throws<ArgumentOutOfRangeException>(() => session.DeleteRange(host, 3, 3, true));
        Throws<ArgumentOutOfRangeException>(() => session.RenderAsync(video, new(0, 1), int.MaxValue, 1));
        session.PlaceVideo(video, 0, 1, 3);
        Throws<InvalidOperationException>(() => session.CreateMulticam(host, [video, video], "Occupied"));
        var clip = session.Tracks(host).Single(t => t.Media == TrackMedia.Video && t.Index == 0).Blocks.Single();
        if (FrameTime.Count(clip.Start, new(30, 1)) != 1) throw new Exception("Leading gap changed");
        var row = session.Tracks(host).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        long at = EditHistory.Position;
        session.PrecisionEdit(host, clip.Id, PrecisionTool.Slip, false, 0);
        session.PrecisionAt(host, [ulong.MaxValue, clip.Id], false, true, 1);
        session.PrecisionAt(host, [clip.Id], false, false, 3);
        session.PrecisionAt(host, [clip.Id], true, true, 1);
        session.PrecisionAt(host, [clip.Id], true, false, 3);
        Throws<InvalidOperationException>(() => session.RemoveEmptyTrack(host, row.Id));
        Throws<ArgumentException>(() => session.ClipCommand(host, [clip.Id], EditOperation.RenameBlocks, "  "));
        Throws<ArgumentException>(() => session.ClipCommand(host, [clip.Id], EditOperation.DeleteClip));
        foreach (double speed in new[] { double.NaN, double.PositiveInfinity, -1d, 0d })
            Throws<ArgumentOutOfRangeException>(() => session.ClipCommand(host, [clip.Id], EditOperation.SetClipsSpeed, speed: speed));
        if (EditHistory.Position != at) throw new Exception("Rejected edit changed history");
        session.SetTrack(row.Id, TrackSwitch.Locked, true);
        Throws<InvalidOperationException>(() => session.RemoveTrack(host, row.Id));
        Throws<InvalidOperationException>(() => session.RemoveEmptyTrack(host, row.Id));
        Throws<InvalidOperationException>(() => session.EditSource(host, video, row.Id, null, 0, 1, 0, false));
        session.SetTrack(row.Id, TrackSwitch.Locked, false);
        EditHistory.Clear();
        Console.WriteLine("PASS: edit guards, thread affinity, render and mix ranges, gaps and camera errors");
    }
}
