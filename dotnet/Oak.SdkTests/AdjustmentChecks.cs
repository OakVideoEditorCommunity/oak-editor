using Quercus;

internal static class AdjustmentChecks
{
    /// <summary>Exercise adjustment layers against underlying tracks.</summary>
    internal static void Run()
    {
        using var session = EditorSession.Create();
        var seq = session.CreateSequence("Adjustment", 320, 180, new(30, 1));
        session.PlaceGenerator(seq, null, 0, 120, VideoGenerator.Solid);
        int count = session.Tracks(seq).Count;
        long before = EditHistory.Position;
        ulong layer = session.PlaceGenerator(seq, null, 15, 90, VideoGenerator.Adjustment);
        // Resolve a lane in the adjustment fixture.
        TimelineTrack Lane() => session.Tracks(seq).Single(t => t.Blocks.Any(b => b.Id == layer && b.IsClip && b.IsAdjustment));
        ulong track = Lane().Id;
        if (EditHistory.Position != before + 1 || session.Tracks(seq).Count != count + 1)
            throw new Exception("Adjustment and its track must share one history step");
        EditHistory.Undo();
        if (session.Tracks(seq).Count != count) throw new Exception("Adjustment undo left its track");
        EditHistory.Redo();
        session.SetTrack(track, TrackSwitch.Locked, true);
        try { session.PlaceGenerator(seq, track, 90, 120, VideoGenerator.Adjustment); throw new Exception("Locked placement"); }
        catch (InvalidOperationException) { }
        try { session.PlanMove(seq, [layer]); throw new Exception("Locked move"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();

        // Read the adjustment layer's current effect graph.
        EffectGraph View() => session.Graph(seq, layer);
        if (View().Nodes.Single(n => n.Id == layer).Role != GraphRole.Clip || View().Effects.Count != 0)
            throw new Exception("Adjustment host is not a clip graph");
        ulong opacity = session.InsertEffect(View(), "org.olivevideoeditor.Olive.opacity");
        if (View().Effects.Single() != opacity) throw new Exception("Missing adjustment effect");
        session.SetParameter(View(), opacity, "opacity_in", -1, "0.25");

        // A trim and a cross-track move must carry the stack and its active interval.
        session.PlanTrim(seq, layer, true).Apply(session, 20);
        session.PlanTrim(seq, layer, false).Apply(session, 100);
        var destination = session.AddTrack(TrackMedia.Video);
        session.PlanMove(seq, [layer]).Apply(session, 5, new ClipMove.Transfer(layer, destination));
        if (Lane().Id != destination || View().Effects.Single() != opacity)
            throw new Exception("Moving the adjustment lost its graph");
        session.DeleteClips(seq, [layer]);
        if (session.Tracks(seq).Any(t => t.Blocks.Any(b => b.IsAdjustment))) throw new Exception("Adjustment delete");
        EditHistory.Undo();
        if (View().Effects.Single() != opacity) throw new Exception("Adjustment undo lost its effect");

        using var copy = EditorSession.RestoreOve(session.CaptureOve());
        ulong id = copy.VideoSequences().Single().Id;
        var restored = copy.Tracks(id).SelectMany(t => t.Blocks).Single(b => b.IsAdjustment);
        if (!restored.IsClip || copy.Graph(id, restored.Id).Effects.Count != 1)
            throw new Exception("Adjustment project round trip");
        foreach (var (frame, expected) in new[] { (24, 1f), (25, .25f), (104, .25f), (105, 1f) })
        {
            float alpha = copy.RenderAsync(id, new(frame, 30), 320, 180).GetAwaiter().GetResult().Pixels.Span[3];
            if (!float.IsFinite(alpha) || Math.Abs(alpha - expected) > .01f)
                throw new Exception($"Adjustment frame {frame}: expected alpha {expected}, got {alpha}");
        }
        Console.WriteLine("ADJUSTMENT_LAYER_OK");
    }
}
