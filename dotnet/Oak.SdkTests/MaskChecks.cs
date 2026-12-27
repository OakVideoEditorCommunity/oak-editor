using Oak.Application;
using Quercus;

internal static class MaskChecks
{
    /// <summary>Check mask editing against the effect graph.</summary>
    internal static void Run(string file)
    {
        var session = EditorSession.Create();
        using var doc = new ProjectDocument(session, Path.GetDirectoryName(file)!);
        var seq = doc.CreateFromMedia(true, [], [file], null);
        var clip = doc.Tracks(seq).SelectMany(t => t.Blocks).Single(t => t.IsClip).Id;
        // Read the active graph after mask changes.
        EffectGraph Graph() => session.Graph(seq, clip);
        const string mask = "org.olivevideoeditor.Olive.mask";
        doc.InsertEffect(Graph(), mask);
        ulong node = Graph().Nodes.Single(n => n.Type == mask).Id;
        // Resolve a point on the mask path.
        string Vertex() => session.Parameters(Graph(), node).Single(f => f.Id == "points_in" && f.Element == 0).Value;
        string old = Vertex();
        doc.ApplyHandleEdit(Graph(), node, "Mask", new Dictionary<string,string> { ["points_in[0]"] = "0 -100" });
        if (Vertex() != "0 -100") throw new Exception("Mask drag " + Vertex());
        doc.Undo();
        if (Vertex() != old) throw new Exception("Mask undo");
        doc.Redo();
        using var copy = EditorSession.RestoreOve(session.CaptureOve());
        var id = copy.VideoSequences().Single().Id;
        var restored = copy.Graph(id, copy.Tracks(id).SelectMany(t => t.Blocks).Single(t => t.IsClip).Id);
        var fields = copy.Parameters(restored, restored.Nodes.Single(n => n.Type == mask).Id);
        if (fields.Count(f => f.Id == "points_in" && f.Element >= 0) != 5) throw new Exception("Mask vertices");
        var pixels = copy.RenderAsync(id, new(0, 1), 512, 512).GetAwaiter().GetResult().Pixels.Span;
        if (pixels[2] > .1 || pixels[(256*512+256)*4+2] < .8 || pixels[(370*512+256)*4+2] > .1)
            throw new Exception($"Mask preview {pixels[2]} {pixels[(256*512+256)*4+2]} {pixels[(370*512+256)*4+2]}");
        copy.ExportAsync(id, file + ".mp4", ExportPreset.H264, false).GetAwaiter().GetResult();
        Console.WriteLine("MASK_OK");
    }
}
