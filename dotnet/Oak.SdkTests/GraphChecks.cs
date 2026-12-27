using Quercus;

internal static class GraphChecks
{
    /// <summary>Verify effect graph edits against rendered pixels.</summary>
    public static void Run(string path)
    {
        GeneratorChecks.Run();
        AudioEffectChecks.CrossSequence(path);
        using var editor = EditorSession.Create();
        var source = editor.Import(path);
        ulong seq = editor.CreateSequence("Effects", 64, 32, new(30, 1));
        editor.SelectSequence(seq);
        editor.PlaceLinked(source, 0, 29);
        AudioEffectChecks.Run(editor, seq);
        var track = editor.Tracks(seq).Single(t => t.Media == TrackMedia.Video && t.Blocks.Count > 0);
        var clip = track.Blocks[0].Id;
        // Read the graph for the current clip.
        EffectGraph Read() => editor.Graph(seq,clip);
        foreach (var type in EditorSession.VideoEffects())
        {
            ulong node = editor.InsertEffect(Read(), type.Id);
            if (!Read().Effects.Contains(node)) throw new Exception("Missing inserted effect " + type.Id);
            var parameters = editor.Parameters(Read(), node);
            if (type.Name == "OCIO LUT")
            {
                var file = parameters.Single(f => f.Id == "lut_file_in");
                const string sample = "测试 🎬/路径.cube";
                editor.SetParameter(Read(), node, file.Id, file.Element, sample);
                if (editor.Parameters(Read(), node).Single(f => f.Id == file.Id).Value != sample)
                    throw new Exception("LUT path changed");
                var folder = Directory.CreateTempSubdirectory();
                try
                {
                    string saved = Path.Combine(folder.FullName, "lut.ove");
                    editor.Save(saved);
                    using var copy = EditorSession.Open(saved);
                    var s = copy.VideoSequences().Single().Id;
                    var c = copy.Tracks(s).Single(t => t.Media == TrackMedia.Video && t.Blocks.Count > 0).Blocks[0].Id;
                    var view = copy.Graph(s, c);
                    if (copy.Parameters(view, view.Effects.Single()).Single(f => f.Id == file.Id).Value != sample)
                        throw new Exception("Reopen LUT path");
                }
                finally { folder.Delete(true); }
                EditHistory.Undo();
                if (editor.Parameters(Read(), node).Single(f => f.Id == file.Id).Value != file.Value)
                    throw new Exception("LUT undo");
            }
            EditHistory.Undo();
        }
        var graph = Read();
        var history = EditHistory.Position;
        try { editor.InsertEffect(graph, "org.olivevideoeditor.Olive.volume"); throw new Exception("Audio in video graph"); }
        catch (ArgumentException) {}
        if (EditHistory.Position != history || !Read().Edges.SequenceEqual(graph.Edges)) throw new Exception("Invalid insert mutated graph");
        var effect = editor.InsertEffect(graph,"org.olivevideoeditor.Olive.opacity");
        graph = Read();
        if (graph.Effects.Single() != effect) throw new Exception("Footage in effect stack");
        try { editor.ChangeEffect(graph, source, EditOperation.EffectRemove); throw new Exception("Removed source"); }
        catch (ArgumentException) {}
        // Resolve the opacity parameter.
        EffectParameter Opacity() => editor.Parameters(Read(), effect).Single(f => f.Id == "opacity_in");
        var alpha = Opacity();
        editor.SetParameter(graph, effect, alpha.Id, alpha.Element, "0.3");
        if (Opacity().Value != "0.3") throw new Exception("Parameter edit");
        EditHistory.Undo();
        if (Opacity().Value != alpha.Value) throw new Exception("Parameter undo");
        var zero = new Rational(0, 1);
        var last = new Rational(2, 3);
        editor.SetParameter(Read(), effect, alpha.Id, alpha.Element, "0", zero);
        editor.SetParameter(Read(), effect, alpha.Id, alpha.Element, "1", last);
        if (Opacity().Keys.Count != 2) throw new Exception("Missing keys");
        // Sample a rendered pixel.
        float Pixel(Rational time) => editor.RenderAsync(seq, time, 64, 32).GetAwaiter().GetResult().Pixels.Span[3];
        float start = Pixel(zero), middle = Pixel(new(1, 3)), end = Pixel(last);
        Console.WriteLine($"OPACITY {start} {middle} {end}");
        if (!float.IsFinite(start) || !float.IsFinite(middle) || !float.IsFinite(end) ||
            Math.Abs(start) > .01 || Math.Abs(middle - .5) > .01 || Math.Abs(end - 1) > .01)
            throw new Exception("Wrong opacity interpolation");
        try
        {
            editor.SetParameter(Read(), effect, alpha.Id, alpha.Element, "1", new(1, long.MaxValue));
            throw new Exception("Rounded key time");
        }
        catch (ArgumentOutOfRangeException) {}
        editor.SetParameter(Read(), effect, alpha.Id, alpha.Element, "0.25", new(4, 6));
        if (Opacity().Keys.Count != 2 || Opacity().Keys.Last().Value != "0.25")
            throw new Exception("Duplicate key");
        EditHistory.Undo();
        editor.RemoveKey(Read(), effect, alpha.Id, alpha.Element, new(4, 6));
        if (Opacity().Keys.Count != 1) throw new Exception("Remove key");
        EditHistory.Undo();
        if (Opacity().Keys.Count != 2) throw new Exception("Undo remove key");
        EditHistory.Undo();
        EditHistory.Undo();
        graph = Read();
        var second = editor.InsertEffect(graph,"org.olivevideoeditor.Olive.opacity");
        editor.ChangeEffect(Read(),second,EditOperation.EffectMove,0);
        if (!Read().Effects.SequenceEqual(new[] { second, effect })) throw new Exception("Effect order");
        editor.ChangeEffect(Read(),second,EditOperation.EffectSetEnabled,enabled:false);
        if (Read().Nodes.Single(n=>n.Id==second).Enabled) throw new Exception("Effect bypass");
        editor.ChangeEffect(Read(),second,EditOperation.EffectRemove);
        graph = Read();
        var edge = graph.Edges.Single(e => e.From == effect);
        try { editor.Disconnect(graph, edge with { Synthetic = true }); throw new Exception("Synthetic wire"); }
        catch (ArgumentException) {}
        try { editor.Disconnect(graph, edge with { Element = 0 }); throw new Exception("Array wire"); }
        catch (ArgumentException) {}
        try { editor.ChangeEffect(graph, effect, EditOperation.EffectMove, -1); throw new Exception("Negative move"); }
        catch (ArgumentException) {}
        try { editor.Connect(graph, effect, effect, edge.Input); throw new Exception("Self-loop"); }
        catch (InvalidOperationException) {}
        try { editor.Connect(graph, source, clip, "missing"); throw new Exception("Missing port"); }
        catch (ArgumentException) {}
        editor.SetTrack(track.Id, TrackSwitch.Locked, true);
        try { editor.Disconnect(graph, edge); throw new Exception("Stale lock"); }
        catch (InvalidOperationException) {}
        try { editor.Disconnect(Read(), edge); throw new Exception("Locked graph"); }
        catch (InvalidOperationException) {}
        EditHistory.Undo();
        graph = Read();
        editor.Disconnect(graph,edge);
        var cut = Read();
        if (cut.Edges.Contains(edge) || !cut.Nodes.Select(n => n.Id).Order().SequenceEqual(graph.Nodes.Select(n => n.Id).Order()))
            throw new Exception("Edge deletion changed nodes");
        try { editor.Disconnect(graph,edge); throw new Exception("Stale graph"); }
        catch (InvalidOperationException) {}
        if (!cut.OffStack.Contains(effect)) throw new Exception("Detached node not editable");
        try { editor.ChangeEffect(cut, effect, EditOperation.EffectRemove); throw new Exception("Stack removal of detached effect"); }
        catch (ArgumentException) {}
        editor.ChangeEffect(cut, effect, EditOperation.EffectSetEnabled, enabled: false);
        if (Read().Nodes.Single(n => n.Id == effect).Enabled) throw new Exception("Detached bypass");
        EditHistory.Undo();
        if (!Read().Nodes.Single(n => n.Id == effect).Enabled) throw new Exception("Detached bypass undo");
        editor.SetParameter(Read(), effect, alpha.Id, alpha.Element, "0.625");
        cut = Read();
        if (Opacity().Value != "0.625" || cut.Edges.Contains(edge)) throw new Exception("Detached edit reconnected graph");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(dir.FullName, "断开.ove");
            editor.Save(file);
            using var restored = EditorSession.Open(file);
            var sequence = restored.VideoSequences().Single().Id;
            var restoredClip = restored.Tracks(sequence).Single(t=>t.Media==TrackMedia.Video && t.Blocks.Count>0).Blocks[0].Id;
            var reopened = restored.Graph(sequence,restoredClip);
            if (reopened.Nodes.Count != cut.Nodes.Count || reopened.Edges.Count != cut.Edges.Count ||
                reopened.Effects.Count != 0 || restored.Parameters(reopened, reopened.OffStack.Single()).Single(p => p.Id == "opacity_in").Value != "0.625")
                throw new Exception("Disconnected nodes not persisted");
        }
        finally { dir.Delete(true); }
        editor.Connect(cut,edge.From,edge.To,edge.Input);
        if (!Read().Edges.Contains(edge) || Read().OffStack.Contains(effect) || Opacity().Value != "0.625") throw new Exception("Reconnect failed");
        editor.Connect(Read(), source, clip, edge.Input);
        if (Read().Edges.Contains(edge) || !Read().Nodes.Any(n => n.Id == effect)) throw new Exception("Replace input");
        EditHistory.Undo();
        if (!Read().Edges.Contains(edge)) throw new Exception("Undo input replacement");

        try { editor.AddMixNode(Read(), EditorSession.TextType); throw new Exception("Added non-mixer"); }
        catch (ArgumentException) { }
        foreach (var type in new[] { EditorSession.Dissolve, EditorSession.KeyMix })
        {
            long startPos = EditHistory.Position;
            var mix = editor.AddMixNode(Read(), type);
            var fresh = Read();
            var node = fresh.Nodes.Single(n => n.Id == mix);
            if (!fresh.OffStack.Contains(mix) || node.Inputs.Count != (type == EditorSession.KeyMix ? 3 : 2))
                throw new Exception($"Missing {type} ports");
            if (type == EditorSession.Dissolve)
            {
                var hidden = new EffectGraph(editor, seq, clip, fresh.Revision, false, fresh.Nodes.ToArray(),
                    [..fresh.Edges, new(source, mix, "mix_in", -1, false)], fresh.Chain.ToArray());
                if (!hidden.IsConnected(mix)) throw new Exception("Non-media incoming edge ignored");
            }
            editor.RemoveMixNode(fresh, mix);
            if (Read().Nodes.Any(n => n.Id == mix)) throw new Exception("Mixer still present");
            EditHistory.Undo();
            editor.Connect(Read(), source, mix, "tex_in");
            editor.Connect(Read(), effect, mix, "blend_in");
            if (type == EditorSession.KeyMix) editor.Connect(Read(), source, mix, "mask_in");
            editor.Connect(Read(), mix, clip, edge.Input);
            try { editor.RemoveMixNode(Read(), mix); throw new Exception("Removed connected mixer"); }
            catch (ArgumentException) { }
            var connected = Read();
            if (!connected.OffStack.Contains(mix) || !connected.Nodes.Single(n => n.Id == mix).Inputs.All(i => i.Connected))
                throw new Exception("Lost input connections");
            if (type == EditorSession.Dissolve)
            {
                var control = editor.Parameters(connected, mix).Single(p => p.Id == "mix_in");
                editor.SetParameter(connected, mix, control.Id, control.Element, "0.5");
            }
            float expected = type == EditorSession.Dissolve ? .8125f : .625f;
            // Compare rendered transparency with the expected value.
            void CheckAlpha(float alpha)
            {
                if (!float.IsFinite(alpha) || Math.Abs(alpha - expected) > .015)
                    throw new Exception($"Unexpected {type} alpha {alpha}");
            }
            CheckAlpha(Pixel(zero));
            var folder = Directory.CreateTempSubdirectory();
            try
            {
                string file = Path.Combine(folder.FullName, "混合.ove");
                editor.Save(file);
                using var restored = EditorSession.Open(file);
                var sequence = restored.VideoSequences().Single().Id;
                CheckAlpha(restored.RenderAsync(sequence, zero, 64, 32).GetAwaiter().GetResult().Pixels.Span[3]);
            }
            finally { folder.Delete(true); }
            if (type == EditorSession.KeyMix)
            {
                editor.Connect(Read(), effect, mix, "mask_in");
                editor.SetParameter(Read(), effect, alpha.Id, alpha.Element, "0");
                float masked = Pixel(zero);
                if (!float.IsFinite(masked) || Math.Abs(masked - 1) > .015)
                    throw new Exception($"Transparent mask did not select base {masked}");
                EditHistory.Undo();
                EditHistory.Undo();
                CheckAlpha(Pixel(zero));
            }
            var branch = Read().Edges.Single(e => e.To == mix && e.Input == "blend_in");
            try { editor.Connect(Read(), mix, effect, "tex_in"); throw new Exception("Cycle accepted"); }
            catch (InvalidOperationException) { }
            editor.Disconnect(Read(), branch);
            if (Read().Edges.Contains(branch) || !Read().Nodes.Any(n => n.Id == effect))
                throw new Exception("Disconnect branch");
            EditHistory.Undo();
            if (!Read().Edges.Contains(branch)) throw new Exception("Undo disconnect");
            CheckAlpha(Pixel(zero));
            while (EditHistory.Position > startPos) EditHistory.Undo();
            if (!Read().Edges.Contains(edge) || Read().Nodes.Any(n => n.Id == mix))
                throw new Exception("Mixer undo");
        }

        editor.AddTrack(TrackMedia.Video);
        var other = editor.PlaceVideo(source, 1, 0, 29);
        var otherTrack = editor.Tracks(seq).Single(t => t.Blocks.Any(b => b.Id == other));
        editor.ConnectNodes(effect, other, edge.Input);
        editor.SetTrack(otherTrack.Id, TrackSwitch.Locked, true);
        if (!Read().Locked) throw new Exception("Shared effect editable through unlocked clip");
        try { editor.ChangeEffect(Read(), effect, EditOperation.EffectSetEnabled, enabled:false); throw new Exception("Shared bypass"); }
        catch (InvalidOperationException) {}
        editor.SetTrack(otherTrack.Id, TrackSwitch.Locked, false);
        if (Read().Locked) throw new Exception("Stale graph lock");
        Console.WriteLine("GRAPH_OK");
    }
}
