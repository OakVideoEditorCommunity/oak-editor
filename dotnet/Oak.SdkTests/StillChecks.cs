using Oak.Application;
using Quercus;

internal static class StillChecks
{
    internal static void Run(string file)
    {
        if (Path.GetFileName(file) == "transform.mov")
        {
            CheckManagedTransform(file);
            return;
        }
        if (Path.GetFileName(file) == "size.png")
        {
            CheckPlacement(file, 256, 192);
            CheckPlacement(file, 64, 48);
            Console.WriteLine("STILL_SIZE_OK");
            return;
        }
        var session = EditorSession.Create();
        using var doc = new ProjectDocument(session, Path.GetDirectoryName(file)!);
        var seq = doc.CreateFromMedia(true, [], [file], null);
        var image = doc.Sources.Single();
        var fps = doc.Sequences.Single(s => s.Id == seq).FrameRate;
        var clip = doc.Tracks(seq).SelectMany(t => t.Blocks).Single(t => t.IsClip);
        if (FrameTime.Count(image.Length, fps) != 125 || FrameTime.Count(clip.End, fps) != 125)
            throw new Exception("Expected five seconds at the fixture's nominal 25 fps");
        bool alpha = Path.GetFileName(file) == "alpha.png";
        void Red(ulong id, int frame)
        {
            var rgb = session.RenderAsync(id, new(frame, 25), 128, 72).GetAwaiter().GetResult().Pixels.Span;
            if (Math.Abs(rgb[3] - (alpha ? .5 : 1)) > .02 || rgb[0] < (alpha ? .65 : .85) || rgb[1] > .15 || rgb[2] > .15) throw new Exception($"Wrong still frame {file} {frame}: {rgb[0]}");
        }
        Red(image.Id, 0);
        Red(seq, 124);
        Red(seq, 1);
        Red(image.Id, 119);
        doc.Move(doc.PlanMove(seq, [clip.Id]), 25);
        doc.Trim(session.PlanTrim(seq, clip.Id, true), 0);
        doc.Trim(session.PlanTrim(seq, clip.Id, false), 180);
        Red(seq, 0);
        Red(seq, 179);
        doc.Trim(session.PlanTrim(seq, clip.Id, true), 7);
        doc.Trim(session.PlanTrim(seq, clip.Id, false), 40);
        Red(seq, 39);
        Red(seq, 7);
        if (alpha) { Console.WriteLine("STILL_ALPHA_OK"); return; }
        var output = file + ".mp4";
        if (File.Exists(output)) throw new IOException("Output already exists");
        session.ExportAsync(seq, output, ExportPreset.H264, false).GetAwaiter().GetResult();
        Console.WriteLine("STILL_OK " + Path.GetExtension(file));
    }

    // A flattened montage would dispatch the built-in transform to OpenFX.
    // Check the actual pixels on both RenderManager paths, including playback.
    private static void CheckManagedTransform(string path)
    {
        EngineLifetime.BindPreviewEngine();
        const int pipeline = 2;
        if (Native.render_manager_init(pipeline) == 0) throw new Exception("Cannot start render pipeline");
        try
        {
            using var session = EditorSession.Create();
            var media = session.Import(path);
            session.CreateSequence("Transform", 256, 144, new(25, 1));
            session.PlaceVideo(media, 0, 0, 45);
            var seq = session.VideoSequences().Single().Id;
            var clip = session.Tracks(seq).SelectMany(t => t.Blocks).Single(b => b.IsClip).Id;
            var node = session.InsertEffect(session.Graph(seq, clip), "org.olivevideoeditor.Olive.transform");
            session.SetParameter(session.Graph(seq, clip), node, "scale_in", -1, "0.5 0.5");
            Check(session.RenderAsync(seq, new(1, 25), 256, 144));
            Check(session.RenderPlaybackAsync(seq, new(2, 25), 256, 144, 2, 1, 1, false));
            Console.WriteLine("MANAGED_TRANSFORM_OK");
        }
        finally { EngineLifetime.Shutdown(); }

        static void Check(Task<DisplayFrame> render)
        {
            var pixels = render.GetAwaiter().GetResult().Pixels.Span;
            if (!(pixels[0] < .05 && pixels[(72 * 256 + 128) * 4] > .8))
                throw new Exception("Expected a centered, half-size red frame");
        }
    }

    private static void CheckPlacement(string path, int width, int height)
    {
        using var original = EditorSession.Create();
        var media = original.Import(path);
        original.CreateSequence("Still", width, height, new(25, 1));
        original.PlaceVideo(media, 0, 0, 125);
        using var copy = EditorSession.RestoreOve(original.CaptureOve());
        var seq = copy.VideoSequences().Single().Id;
        var clip = copy.Tracks(seq).SelectMany(t => t.Blocks).Single(b => b.IsClip).Id;
        if (copy.StillExtent(clip) != (128, 72) || copy.StillExtent(seq) != null) throw new Exception("Still extent round-trip");
        void Bounds(int w, int h, int divider = 1)
        {
            int x = width / divider, y = height / divider;
            var pixels = copy.RenderAsync(seq, new(1, 25), x, y).GetAwaiter().GetResult().Pixels.Span;
            for (int j = 0; j < y; j++)
            for (int i = 0; i < x; i++)
            {
                bool inside = Math.Abs(2*i + 1 - x) < w / divider && Math.Abs(2*j + 1 - y) < h / divider;
                float red = pixels[(j*x+i)*4];
                if (inside ? red < .8 : red > .1)
                    throw new Exception($"Still {w}x{h} in {x}x{y} at {i},{j} unexpected red {red}");
            }
        }
        Bounds(128, 72);
        Bounds(128, 72, 2);
        EffectGraph Graph() => copy.Graph(seq, clip);
        var node = copy.InsertEffect(Graph(), "org.olivevideoeditor.Olive.transform");
        copy.SetParameter(Graph(), node, "scale_in", -1, "0.25 0.5");
        Bounds(32, 18);
        copy.SetParameter(Graph(), node, "uniform_scale_in", -1, "0");
        Bounds(32, 36);
    }
}
