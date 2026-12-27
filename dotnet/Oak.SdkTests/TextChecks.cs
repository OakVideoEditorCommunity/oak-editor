using Quercus;

internal static class TextChecks
{
    /// <summary>Exercise generated text against rendered output.</summary>
    public static void Run()
    {
        using var session = EditorSession.Create();
        var seq = session.CreateSequence("Title", 640, 360, new(30, 1));
        int count = session.Tracks(seq).Count;
        long before = EditHistory.Position;
        const string source = "Test 文字";
        var id = session.PlaceTitle(seq, null, 10, 70, source);
        var lane = session.Tracks(seq).Single(t => t.Blocks.Any(b => b.Id == id));
        if (EditHistory.Position != before + 1 || session.Tracks(seq).Count != count + 1)
            throw new Exception("Title group");
        EditHistory.Undo();
        if (session.Tracks(seq).Count != count) throw new Exception("Undo title");
        EditHistory.Redo();
        var graph = session.Graph(seq, id);
        var generator = session.Title(graph)!.Value.Node;
        if (graph.Effects.Count != 0) throw new Exception("Text exposed as removable effect");
        try { session.ChangeEffect(graph, generator, EditOperation.EffectRemove); throw new Exception("Removed text"); }
        catch (ArgumentException) { }
        if (session.Title(graph)?.Text != source) throw new Exception("Title redo");
        try { session.PlaceTitle(seq, lane.Id, 15, 40, "overwrite"); throw new Exception("Occupied"); }
        catch (InvalidOperationException) { }
        try { session.ReviseTitle(graph, "stale", "changed"); throw new Exception("Stale title"); }
        catch (InvalidOperationException) { }
        // Count illuminated text pixels.
        bool Lit(int frame)
        {
            var pixels = session.RenderAsync(seq, new(frame, 30), 640, 360).GetAwaiter().GetResult().Pixels.Span;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i] > .1f) return true;
            return false;
        }
        if (Lit(9) || !Lit(10) || !Lit(69)) throw new Exception("Text render range");
        // Find a title parameter.
        string Field(string name) => session.Parameters(session.Graph(seq, id), generator).Single(f => f.Id == name).Value;
        // Apply a title parameter edit.
        void Set(string name, string value) => session.SetParameter(session.Graph(seq, id), generator, name, -1, value);
        var extent = session.TitleExtent(generator, new(0, 1));
        if (Field("auto_size_in") != "1" || extent.Width <= 0 || extent.Height <= 0 ||
            Field("halign_in") != "1" || Field("valign_in") != "1")
            throw new Exception("Auto-size and alignment defaults");
        Set("font_size_in", "20");
        var small = session.TitleExtent(generator, new(0, 1));
        if (small.Width >= extent.Width || small.Height >= extent.Height) throw new Exception("Title did not shrink");
        long beforeSize = EditHistory.Position;
        Set("size_in", "600 300");
        if (EditHistory.Position != beforeSize + 1 || Field("auto_size_in") != "0") throw new Exception("Resize group");
        EditHistory.Undo();
        if (Field("auto_size_in") != "1" || session.TitleExtent(generator, new(0, 1)) != small)
            throw new Exception("Resize undo");
        EditHistory.Redo();
        // Locate the first visible pixel for alignment checks.
        (int X, int Y) FirstPixel(string alignment)
        {
            Set("halign_in", alignment);
            Set("valign_in", alignment);
            var pixels = session.RenderAsync(seq, new(10, 30), 640, 360).GetAwaiter().GetResult().Pixels.Span;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i] > .1f) return (i / 4 % 640, i / 4 / 640);
            throw new Exception("Missing aligned text");
        }
        var topLeft = FirstPixel("0");
        var last = FirstPixel("2");
        if (last.X - topLeft.X < 250 || last.Y - topLeft.Y < 150)
            throw new Exception($"Title alignment {topLeft} -> {last}");
        // Restore the font size, text box, and four alignment edits.
        for (int i = 0; i < 6; i++) EditHistory.Undo();
        if (EditHistory.Position != beforeSize - 1 || session.TitleExtent(generator, new(0, 1)) != extent)
            throw new Exception("Alignment history");
        foreach (var (head, frame) in new[] { (true, 4L), (true, 14L), (false, 50L), (false, 78L) })
        {
            session.PlanTrim(seq, id, head).Apply(session, frame);
            long start = head ? frame : 10, end = head ? 70 : frame;
            if (Lit((int)start - 1) || !Lit((int)start) || !Lit((int)end - 1))
                throw new Exception("Title render after trim");
            EditHistory.Undo();
        }
        graph = session.Graph(seq, id);
        const string revised = "Revised\n标题";
        session.ReviseTitle(graph, source, revised);
        EditHistory.Undo();
        if (session.Title(session.Graph(seq, id))?.Text != source) throw new Exception("Undo text");
        EditHistory.Redo();
        session.SetTrack(lane.Id, TrackSwitch.Locked, true);
        try { session.PlaceTitle(seq, lane.Id, 70, 80, "locked"); throw new Exception("Locked placement"); }
        catch (InvalidOperationException) { }
        try { session.ReviseTitle(session.Graph(seq, id), revised, "locked"); throw new Exception("Locked text"); }
        catch (InvalidOperationException) { }
        session.SetTrack(lane.Id, TrackSwitch.Locked, false);
        var next = session.PlaceTitle(seq, lane.Id, 70, 80, "Next");
        var captions = session.ReadCaptions(seq);
        var position = EditHistory.Position;
        session.PrepareTitleConversion(seq, [next, id], null, "zh")();
        var converted = session.ReadCaptions(seq).Tracks.Last();
        if (converted.Language != "zh" || converted.Cues.Count != 2 || converted.Cues[0].Text != revised ||
            converted.Cues[0].Start != 10 || converted.Cues[1].End != 80 || EditHistory.Position != position + 1)
            throw new Exception("Text conversion timing or history");
        try { session.PrepareTitleConversion(seq, [id], null, "und")(); throw new Exception("Converted disabled title"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        if (session.ReadCaptions(seq).Tracks.Count != captions.Tracks.Count) throw new Exception("Undo conversion");
        session.ReplaceCaptions(seq, captions, captions.AddTrack("Existing").Insert(captions.Tracks.Count, 50, 60, "Test"));
        var existing = session.ReadCaptions(seq).Tracks.Last();
        try { session.PrepareTitleConversion(seq, [next, id], existing.Id, "und")(); throw new Exception("Overlap"); }
        catch (InvalidOperationException) { }
        session.PrepareTitleConversion(seq, [next], existing.Id, "und")();
        if (session.ReadCaptions(seq).Tracks.Last().Cues.Count != 2) throw new Exception("Existing target");
        EditHistory.Undo();
        EditHistory.Undo();
        const string opacity = "org.olivevideoeditor.Olive.opacity";
        var first = session.InsertEffect(session.Graph(seq, id), opacity);
        var second = session.InsertEffect(session.Graph(seq, id), opacity);
        session.ChangeEffect(session.Graph(seq, id), second, EditOperation.EffectMove, 0);
        if (!session.Graph(seq, id).Chain.SequenceEqual([generator, second, first]) || !Lit(10))
            throw new Exception("Title stack order");
        const string design = "<input id=\"caption_design_v1\"><primary><standard><track>";
        var xml = System.Text.Encoding.UTF8.GetString(session.CaptureOve());
        var styled = session.ReadCaptions(seq).AddTrack("Title").Insert(0, 0, 60, revised);
        var payload = System.Security.SecurityElement.Escape(System.Text.Encoding.UTF8.GetString(styled.Encode()));
        var rich = xml.Replace(design + "</track>", design + payload + "</track>");
        using (var protectedCopy = EditorSession.RestoreOve(System.Text.Encoding.UTF8.GetBytes(rich)))
        {
            var sequence = protectedCopy.VideoSequences().Single().Id;
            var blocks = protectedCopy.Tracks(sequence).SelectMany(t => t.Blocks).Where(b => b.IsClip).ToArray();
            if (blocks.Length != 2 || blocks.Any(b => protectedCopy.Title(protectedCopy.Graph(sequence, b.Id)) != null))
                throw new Exception("Caption design exposed to plain text editing");
            var protectedGraph = protectedCopy.Graph(sequence, blocks[0].Id);
            var textNode = protectedGraph.Nodes.Single(n => n.Type.EndsWith(".text3")).Id;
            try
            {
                protectedCopy.SetParameter(protectedGraph, textNode, "plain_text_in", -1, "Modified");
                throw new Exception("Caption design modified through parameter API");
            }
            catch (InvalidOperationException) { }
        }
        using var copy = EditorSession.RestoreOve(session.CaptureOve());
        var restored = copy.VideoSequences().Single().Id;
        var clips = copy.Tracks(restored).Single(t => t.Blocks.Count(b => b.IsClip) == 2).Blocks.Where(b => b.IsClip);
        var titles = clips.Select(c => copy.Title(copy.Graph(restored, c.Id))?.Text);
        if (!titles.SequenceEqual([revised, "Next"])) throw new Exception("Title persistence");
        var reopened = copy.Graph(restored, clips.First().Id);
        var values = copy.Parameters(reopened, copy.Title(reopened)!.Value.Node);
        foreach (var input in new[] { "auto_size_in", "halign_in", "valign_in" })
        {
            var value = values.Single(p => p.Id == input);
            if (value.Value != "1" || input != "auto_size_in" && value.Kind != ParameterKind.Combo)
                throw new Exception($"Missing title setting {input}: {value.Kind} {value.Value}");
        }
        Console.WriteLine("TEXT_CLIPS_OK");
    }
}
