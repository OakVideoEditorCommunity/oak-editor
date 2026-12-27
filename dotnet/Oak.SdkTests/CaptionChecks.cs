using Quercus;

internal static class CaptionChecks
{
    /// <summary>Exercise caption rendering and editing.</summary>
    public static void Run()
    {
        using var session = EditorSession.Create();
        ulong seq = session.CreateSequence("Captions", 640, 360, new(30000, 1001));
        try { session.ReadCaptions(0); throw new Exception("Invalid caption sequence"); }
        catch (InvalidDataException) { }
        var empty = session.ReadCaptions(seq);
        var pair = empty.AddTrack("字幕", "zh-Hans", 1).AddTrack("English", "en")
            .Insert(0, 0, 15, "A 上方").Insert(1, 0, 30, "B Bottom");
        var format = new Sequence(seq, "Captions", 640, 360, new(30000, 1001));
        foreach (string ext in new[] { "srt", "vtt", "ass" })
        {
            string text = pair.SerializeSubtitles(1, ext, format);
            if (ext == "srt" && !text.Contains("00:00:00,000 --> 00:00:01,001"))
                throw new Exception("Wrong SRT timebase");
            var preview = pair.PreviewSubtitles(System.Text.Encoding.UTF8.GetBytes(text), ext, format.FrameRate);
            if (preview.Document.Tracks.Count != 3 || preview.Document.Tracks[2].Cues.Single() is not
                { Start: 0, End: 30, Text: "B Bottom" } || (preview.Warnings.Length == 0) != (ext == "srt"))
                throw new Exception($"Bad {ext} preview");
            var raw = System.Text.Encoding.UTF8.GetBytes(text);
            var inserted = pair.PreviewSubtitles(raw, ext, format.FrameRate, 0, "und", 15).Document;
            if (inserted.Tracks.Count != 2 || inserted.Tracks[0].Cues[1].Start != 15 ||
                inserted.Tracks[0].Language != "zh-Hans") throw new Exception("Existing caption track import");
            var spill = pair.PreviewSubtitles(raw, ext, format.FrameRate, 0).Document;
            if (spill.Tracks[2].Language != "zh-Hans") throw new Exception("Caption overflow language");
            foreach (var (index, tag, offset) in new[] { (-1, "bad_tag", 0L), (3, "und", 0L), (0, "und", long.MaxValue) })
            {
                try { pair.PreviewSubtitles(raw, ext, format.FrameRate, index, tag, offset); throw new Exception("Invalid import"); }
                catch (InvalidDataException) { }
            }
        }
        var full = empty;
        for (int i = 0; i < 256; i++) full = full.AddTrack($"S{i + 1}");
        byte[] single = "1\n00:00:00,000 --> 00:00:01,000\nOne\n"u8.ToArray();
        try { full.PreviewSubtitles(single, "srt", format.FrameRate); throw new Exception("Track limit"); }
        catch (InvalidDataException) { }
        if (full.PreviewSubtitles(single, "srt", format.FrameRate, 255).Document.Tracks[255].Cues.Single().Text != "One")
            throw new Exception("Existing target at track limit");
        try { empty.PreviewSubtitles([255], "vtt", format.FrameRate); throw new Exception("Invalid UTF-8"); }
        catch (InvalidDataException) { }
        try { pair.SerializeSubtitles(2, "srt", format); throw new Exception("Invalid track"); }
        catch (InvalidDataException) { }
        long before = EditHistory.Position;
        session.ReplaceCaptions(seq, empty, pair);
        try { session.ReplaceCaptions(seq, empty, pair); throw new Exception("Stale overwrite"); }
        catch (InvalidOperationException) { }
        var current = session.ReadCaptions(seq);
        if (EditHistory.Position != before + 1 || current.Tracks.Count != 2 ||
            session.Tracks(seq).Count(t => t.Media == TrackMedia.Subtitle) != 2 ||
            current.Tracks[0].Cues[0] != pair.Tracks[0].Cues[0]) throw new Exception("Caption transaction");
        // Compare the observed caption state.
        void Check(int tick, bool top, bool bottom)
        {
            var frame = session.RenderAsync(seq, new(tick * 1001, 30000), 640, 360).GetAwaiter().GetResult();
            // Count visible subtitle pixels.
            bool Lit(int half)
            {
                var data = frame.Pixels.Span;
                for (int p = half * data.Length / 2; p < (half + 1) * data.Length / 2; p += 4)
                    if (data[p] > .05f) return true;
                return false;
            }
            if (Lit(0) != top || Lit(1) != bottom)
                throw new Exception($"Caption pixels at {tick}: {Lit(0)} {Lit(1)}");
        }
        Check(14, true, true);
        Check(15, false, true);
        session.ReplaceCaptions(seq, current, current.Configure(1, false, true, 7));
        Check(0, true, false);
        EditHistory.Undo();
        Check(0, true, true);
        EditHistory.Redo();
        Check(0, true, false);
        var doc = session.ReadCaptions(seq);
        var cue = doc.Tracks[0].Cues.Single();
        session.ReplaceCaptions(seq, doc, doc.Revise(0, cue.Id, 2, 12, "更新 🎬"));
        Check(0, false, false);
        Check(2, true, false);
        EditHistory.Undo();
        Check(0, true, false);
        EditHistory.Redo();
        Check(0, false, false);
        var revised = session.ReadCaptions(seq);
        var shifted = revised.Layout(0) with { Y = .55, Width = .8, Alignment = 0 };
        session.ReplaceCaptions(seq, revised, revised.Position(0, 1, shifted));
        Check(2, false, true);
        EditHistory.Undo();
        Check(2, true, false);
        EditHistory.Redo();
        Check(2, false, true);
        var plain = session.ReadCaptions(seq);
        var red = plain.Style(0) with { Motion = CaptionMotion.Fade, Unit = CaptionUnit.Line,
            Color = "FF0000FF", Size = .08, Duration = 6 };
        var custom = plain.SetStyle(0, cue.Id, red);
        session.ReplaceCaptions(seq, plain, custom);
        // Measure rendered signal energy.
        double Energy(int tick, int channel)
        {
            var frame = session.RenderAsync(seq, new(tick * 1001, 30000), 640, 360).GetAwaiter().GetResult();
            var data = frame.Pixels.Span;
            double sum = 0;
            for (int p = channel; p < data.Length; p += 4) sum += Math.Abs(data[p]);
            return sum;
        }
        double early = Energy(2, 0), late = Energy(9, 0), green = Energy(9, 1);
        if (!(late > 5 && early < late * .5 && green < late * .2))
            throw new Exception($"Caption animation or color {early}, {late}, {green}");
        EditHistory.Undo();
        if (!(Energy(2, 1) > 5)) throw new Exception("Caption appearance undo");
        EditHistory.Redo();
        using var copy = EditorSession.RestoreOve(session.CaptureOve());
        var restored = copy.ReadCaptions(copy.VideoSequences().Single().Id);
        if (restored.Layout(0) != shifted || restored.Layout(1) != revised.Layout(1))
            throw new Exception("Lost per-track position");
        if (restored.Style(0, cue.Id) != red || restored.Style(0) != plain.Style(0))
            throw new Exception("Caption override");
        var tracks = restored.Tracks;
        if (tracks[0].Cues.Single() != (cue with { Start = 2, End = 12, Text = "更新 🎬" }))
            throw new Exception("Lost cue identity or edits");
        if (!tracks[1].Locked || tracks[1].Visible || tracks[0].Id != current.Tracks[0].Id ||
            tracks[1].Cues.Single().Text != "B Bottom") throw new Exception("Caption restore");
        EditHistory.Clear();
        Console.WriteLine("PASS: simultaneous caption planes, boundary, visibility, history, persistence");
    }
}
