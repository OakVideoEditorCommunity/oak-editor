using System.Diagnostics;
using Quercus;

internal sealed partial class Workspace
{
    // Opt-in hardware run. Synthetic silent MP4 layers or two linked MOV sources with audio.
    // Count distinct compositor acknowledgements, independent of UI polling.
    /// <summary>Exercise simultaneous playback with the supplied media fixtures.</summary>
    internal async Task VerifyMultitrackPlayback()
    {
        string folder = Environment.GetEnvironmentVariable("OAK_INPUT_DIR") ?? throw new ArgumentException("OAK_INPUT_DIR");
        int tracks = int.Parse(Environment.GetEnvironmentVariable("TRACKS") ?? "4");
        if (tracks is not (2 or 4)) throw new ArgumentOutOfRangeException(nameof(tracks));
        bool dualAv = Environment.GetEnvironmentVariable("OAK_TEST_DUAL_AV") == "1";
        if (dualAv && tracks != 2) throw new ArgumentException("Dual AV requires two tracks");
        int rate = 120 / tracks;
        Rational fps = dualAv ? new(30000, 1001) : new(rate, 1);
        var session = EditorSession.Create();
        var sources = Enumerable.Range(dualAv || tracks == 4 ? 1 : 5, tracks)
            .Select(n => session.Import(Path.Combine(folder, n + (dualAv ? ".mov" : ".mp4")))).ToArray();
        var seq = session.CreateSequence("Multitrack", 3840, 2160, fps);
        for (int i = 0; i < tracks; i++)
        {
            if (i > 0) session.AddTrack(TrackMedia.Video);
            if (dualAv) session.PlaceLinked(sources[i], 0, 900, 0, (nuint)i, (nuint)i);
            else session.PlaceVideo(sources[i], (nuint)i, 0, rate * 30);
        }
        Begin(session);
        sequenceViewer.Load(document, seq, 3840, 2160, fps, new(30, 1), dualAv);
        await sequenceViewer.Pending;
        await sequenceViewer.VerifyRaster(3840, 2160, 0);
        await Task.Delay(1500);
        bool diagnose = Environment.GetEnvironmentVariable("OAK_TEST_DIAGNOSTICS") == "1";
        if (diagnose) sequenceViewer.ShowDiagnostics();
        sequenceViewer.ClickPlay();
        await Task.Delay(1500);
        long start = sequenceViewer.Position;
        long count = sequenceViewer.PresentationCount;
        var elapsed = Stopwatch.StartNew();
        await Task.Delay(dualAv ? 12000 : 24000);
        elapsed.Stop();
        long frames = sequenceViewer.PresentationCount - count;
        long advanced = sequenceViewer.Position - start;
        Console.WriteLine(FormattableString.Invariant($"LIVE tracks={tracks} frames={frames} seconds={elapsed.Elapsed.TotalSeconds:F3} fps={frames / elapsed.Elapsed.TotalSeconds:F2} playhead={advanced}"));
        if (transport.Active != sequenceViewer || frames <= 0 || advanced <= 0) throw new Exception("Playback stalled");
        Console.WriteLine($"LOOKAHEAD peak={sequenceViewer.PeakLookahead}");
        if (dualAv) Console.WriteLine($"DUAL_AV underruns={transport.Underruns}");
        sequenceViewer.Pause();
        if (diagnose) sequenceViewer.VerifyDiagnostics();
        await sequenceViewer.Pending;
        await Task.Delay(300);
        if (!sequenceViewer.Displayed || sequenceViewer.NeedsCpuPreview) throw new Exception("Missing stopped frame");
        if (dualAv)
        {
            sequenceViewer.VerifyStoppedPixels();
            sequenceViewer.Seek(30);
            await sequenceViewer.Pending;
            await Task.Delay(300);
            sequenceViewer.VerifyStoppedPixels();
            if (sequenceViewer.Position != 30) throw new Exception("Incorrect scrub position");
            long before = sequenceViewer.PresentationCount;
            sequenceViewer.ClickPlay();
            await Task.Delay(2000);
            if (transport.Active != sequenceViewer || sequenceViewer.Position <= 30 ||
                sequenceViewer.PresentationCount <= before) throw new Exception("AV resume stalled");
            sequenceViewer.Pause();
            await sequenceViewer.Pending;
            await Task.Delay(300);
            sequenceViewer.VerifyStoppedPixels();
            Console.WriteLine("DUAL_AV_OK");
        }
        Close();
    }
}

internal sealed partial class Viewer
{
    /// <summary>Verify that stopping drains prefetch and leaves displayable pixels.</summary>
    internal void VerifyStoppedPixels()
    {
        if (transport.Active == this || upcoming.Count != 0 || tail != null || !Displayed || NeedsCpuPreview ||
            image?.Frame.Pixels.Length != 3840 * 2160 * 4)
            throw new Exception("Stopped AV preview retained speculative frames or lost its CPU pixels");
    }
}

internal sealed partial class Viewer
{
    internal void VerifyDiagnostics()
    {
        if (diagnostics is not { IsVisible: true } panel || measured == null)
            throw new Exception("Missing playback diagnostics");
        Console.WriteLine($"DIAGNOSTICS {panel.RateLine.Text}\n{panel.Details.Text}\n{panel.Advice.Text}");
        if (originalChoice != 1 || divisor != 1)
            throw new Exception("Diagnostics changed the manual preview choice");
        panel.Close();
    }
}
