using Quercus;

internal static class GeneratorChecks
{
    /// <summary>Exercise generated clip types through the SDK.</summary>
    internal static void Run()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "测试.wav");
            using var tone = EditorSession.Create();
            var id = tone.CreateSequence("Tone", 320, 180, new(30000, 1001));
            var before = EditHistory.Position;
            int count = tone.Tracks(id).Count;
            tone.BeginEditGroup("Outer");
            try
            {
                try { tone.PlaceTestTone(id, 30, path); throw new Exception("Nested tone group accepted"); }
                catch (InvalidOperationException) { }
                if (File.Exists(path)) throw new Exception("Nested group created a file");
            }
            finally { tone.FinishEditGroup(false); }
            tone.PlaceTestTone(id, 30, path);
            if (EditHistory.Position != before + 1 || tone.Tracks(id).Count != count + 1)
                throw new Exception("Tone group");
            EditHistory.Undo();
            if (tone.Tracks(id).Count != count || !File.Exists(path)) throw new Exception("Tone undo");
            EditHistory.Redo();
            using var copy = EditorSession.RestoreOve(tone.CaptureOve());
            var seq = copy.VideoSequences().Single().Id;
            var mix = copy.MixAsync(seq, 0, 96000).GetAwaiter().GetResult();
            if (mix.Take(48000 * 2).Any(x => x != 0) || mix.Max() is < .095f or > .105f)
                throw new Exception("Test tone timing or amplitude: " + mix.Max());
            var row = copy.Tracks(seq).SelectMany(t => t.Blocks).Single(b => b.IsClip);
            if (row.Start.Numerator * 30000 != 30 * 1001 * row.Start.Denominator ||
                row.End.Numerator * 30000 != 180 * 1001 * row.End.Denominator)
                throw new Exception("Test tone extent");
            copy.PlanTrim(seq, row.Id, false).Apply(copy, 150);
            var tail = copy.MixAsync(seq, 4 * 48000, 96000).GetAwaiter().GetResult();
            if (tail.Take(48000).Max() < .095f || tail.Skip(48240 * 2).Any(x => x != 0))
                throw new Exception("Test tone trim did not silence the tail");
            Console.WriteLine("TONE_OK");
        }
        finally { folder.Delete(true); }

        using (var ntsc = EditorSession.Create())
        {
            var id = ntsc.CreateSequence("NTSC", 320, 180, new(30000, 1001));
            var clip = ntsc.PlaceGenerator(id, null, 0, 90, VideoGenerator.Solid);
            var lane = ntsc.Tracks(id).Single(t => t.Blocks.Any(b => b.Id == clip));
            long before = EditHistory.Position;
            try { ntsc.PlanTrim(id, clip, false).Apply(ntsc, 2200001); throw new Exception("Inexact trim accepted"); }
            catch (ArgumentOutOfRangeException) { }
            try { ntsc.PlaceGenerator(id, lane.Id, 3, 91, VideoGenerator.Shape); throw new Exception("Overlap accepted"); }
            catch (InvalidOperationException) { }
            if (EditHistory.Position != before) throw new Exception("Rejected edit changed history");
            ntsc.PlanTrim(id, clip, false).Apply(ntsc, 6);
            ntsc.PlaceGenerator(id, lane.Id, 2200010, 2200100, VideoGenerator.Shape);
            before = EditHistory.Position;
            try { ntsc.PlanTrim(id, clip, false).Apply(ntsc, 9); throw new Exception("Inexact gap accepted"); }
            catch (ArgumentOutOfRangeException) { }
            if (EditHistory.Position != before) throw new Exception("Inexact gap changed history");
        }
        AdjustmentChecks.Run();
        foreach (var kind in Enum.GetValues<VideoGenerator>().Where(k => k != VideoGenerator.Adjustment))
        {
            using var session = EditorSession.Create();
            var seq = session.CreateSequence("Generated", 320, 180, new(30, 1));
            var tracks = session.Tracks(seq).Count;
            long before = EditHistory.Position;
            var clip = session.PlaceGenerator(seq, null, 0, 90, kind);
            if (EditHistory.Position != before + 1 || session.Tracks(seq).Count != tracks + 1)
                throw new Exception("Generator placement history");
            EditHistory.Undo();
            if (session.Tracks(seq).Count != tracks || session.SequenceLength(seq).Numerator != 0)
                throw new Exception("Generator undo left a track or clip");
            EditHistory.Redo();
            var graph = session.Graph(seq, clip);
            if (!graph.Nodes.Any(n => graph.Chain.Contains(n.Id) && n.Type == EditorSession.GeneratorType(kind)))
                throw new Exception("Generator not connected: " + kind);
            session.PlanTrim(seq, clip, false).Apply(session, 105);
            session.PlanTrim(seq, clip, true).Apply(session, 3);
            using var reopened = EditorSession.RestoreOve(session.CaptureOve());
            var restored = reopened.VideoSequences().Single().Id;
            var row = reopened.Tracks(restored).SelectMany(t => t.Blocks).Single(t => t.IsClip);
            if (row.End.Numerator * 30 != 105 * row.End.Denominator || row.Start.Numerator * 30 != 3 * row.Start.Denominator)
                throw new Exception("Generator timing");
            var saved = reopened.Graph(restored, row.Id);
            if (!saved.Nodes.Any(n => saved.Chain.Contains(n.Id) && n.Type == EditorSession.GeneratorType(kind)))
                throw new Exception("Generator lost on reopen: " + kind);
            var frame = reopened.RenderAsync(restored, new(1, 2), 320, 180).GetAwaiter().GetResult();
            var pixels = frame.Pixels.ToArray();
            if (!pixels.All(float.IsFinite)) throw new Exception("Non-finite generator");
            var colors = pixels.Chunk(4).Select(p => (p[0],p[1],p[2])).Distinct().Count();
            if (kind == VideoGenerator.ColorBars && colors < 6) throw new Exception("Missing bars: " + colors);
            if (kind == VideoGenerator.Shape && (colors < 2 || !pixels.Chunk(4).Any(p => p[3] > 0.9 && p.Take(3).Max() > 0.1)))
                throw new Exception("Shape not visible");
            if (kind == VideoGenerator.Solid && (colors != 1 || pixels[0] < 0.9 || pixels[1] > 0.1 || pixels[2] > 0.1 || pixels[3] < 0.9))
                throw new Exception("Solid not red: " + string.Join(",", pixels.Take(4)));
            if (kind == VideoGenerator.Empty)
            {
                var source = saved.Nodes.Single(n => saved.Chain.Contains(n.Id) && n.Type == EditorSession.GeneratorType(kind));
                var color = reopened.Parameters(saved, source.Id).Single(f => f.Id == "color_in");
                if (color.Value != "0 0 0 0") throw new Exception("Unexpected placeholder color: " + color.Value);
                reopened.SetParameter(saved, source.Id, "color_in", -1, "0 1 0 1");
                var green = reopened.RenderAsync(restored, new(1, 2), 320, 180).GetAwaiter().GetResult().Pixels.Span;
                if (green[1] < .9 || green[3] < .9) throw new Exception("Placeholder was not editable");
                reopened.PlaceGenerator(restored, null, 0, 90, VideoGenerator.Empty);
                var layered = reopened.RenderAsync(restored, new(1, 2), 320, 180).GetAwaiter().GetResult().Pixels.Span;
                if (!green.SequenceEqual(layered)) throw new Exception("Transparent placeholder covered the lower track");
            }
            Console.WriteLine($"GENERATOR_OK {kind} colors={colors}");
        }
    }
}
