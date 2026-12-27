using Quercus;

internal static class OpenFxChecks
{
    /// <summary>Verify assistant access to installed OpenFX effects.</summary>
    private static void CheckAssistant(string plugin)
    {
        var root = Directory.CreateTempSubdirectory("oak-agent-ofx-");
        try
        {
            using var doc = new Oak.Application.ProjectDocument(EditorSession.Create(), root.FullName);
            ulong id = doc.Create(new Sequence(0, "Assistant", 64, 32, new Rational(30, 1)));
            doc.PlaceTitle(id, null, 0, 60, "Test");
            var tools = new Oak.Application.AutonomousTools(doc, doc.Sequences.Single(), false, true);
            var list = tools.Call("effect_types", new() { ["query"] = "TEST-PLUGIN" })["effects"]!.AsArray();
            if (!list.Any(f => f!["type_id"]!.GetValue<string>() == plugin && f["openfx"]!.GetValue<bool>()))
                throw new Exception("Assistant omitted OFX filter");
            string clip = doc.Tracks(id).SelectMany(t => t.Blocks).Single(b => b.IsClip).Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string fx = tools.Call("effect_add", new() { ["clip"] = clip, ["type_id"] = plugin })["effect"]!.GetValue<string>();
            // Look for the installed effect in the assistant's clip chain.
            bool Listed() => tools.Call("effect_chain", new() { ["clip"] = clip })["effects"]!.AsArray()
                .Any(f => f!["effect"]!.GetValue<string>() == fx && f["enabled"]!.GetValue<bool>());
            if (!Listed()) throw new Exception("OFX missing from assistant stack");
            tools.Call("effect_set_param", new() { ["clip"] = clip, ["effect"] = fx, ["input"] = "gain", ["value"] = "0.25" });
            tools.Call("effect_keyframe", new() { ["clip"] = clip, ["effect"] = fx, ["input"] = "animatedGain", ["value"] = "0.5", ["time"] = .5 });
            var fields = tools.Call("effect_params", new() { ["clip"] = clip, ["effect"] = fx })["params"]!.AsArray();
            if (fields.Single(p => p!["input"]!.GetValue<string>() == "gain")!["value"]!.GetValue<string>() != "0.25" ||
                fields.Single(p => p!["input"]!.GetValue<string>() == "animatedGain")!["key_count"]!.GetValue<int>() != 1)
                throw new Exception("Assistant OFX parameters");
            tools.Call("effect_enable", new() { ["clip"] = clip, ["effect"] = fx, ["enabled"] = false });
            if (Listed()) throw new Exception("OFX bypass");
            tools.Call("effect_remove", new() { ["clip"] = clip, ["effect"] = fx });
            if (tools.Call("effect_chain", new() { ["clip"] = clip })["effects"]!.AsArray().Any(f => f!["effect"]!.GetValue<string>() == fx))
                throw new Exception("OFX removal");
            Console.WriteLine("ASSISTANT_OFX_OK");
        }
        finally { root.Delete(true); }
    }

    /// <summary>Exercise the host against the available plug-in fixtures.</summary>
    public static void Run(string worker)
    {
        try
        {
            if (EditorSession.EnableOpenFx(worker) < 1) throw new Exception("No plugins");
            var items = EditorSession.VideoEffects();
            const string plugin = "org.quercus.test-plugin";
            var type = items.Single(t => t.Id == plugin);
            if (type.OpenFxGroup != "Quercus/测试") throw new Exception($"OFX grouping lost: {type.OpenFxGroup}");
            var registered = EditorSession.NodeTypes();
            if (!registered.Any(t => t.Id == plugin && type.Name == $"OFX · {t.Label} ({t.Category})") ||
                !registered.Any(t => t.Id == plugin + ".metadata.generator") ||
                !registered.Any(t => t.Id == plugin + ".metadata.transition"))
                throw new Exception("Node catalog omitted registered OFX contexts");
            if (items.Any(t => t.Id == plugin + ".metadata.generator" || t.Id == plugin + ".metadata.transition"))
                throw new Exception("Non-filter OFX contexts in video stack");
            CheckAssistant(plugin);
            try { EditorSession.EnableOpenFx(worker); throw new Exception("Second host"); }
            catch (InvalidOperationException) { }
            using var session = EditorSession.Create();
            ulong sequence = session.CreateSequence("OFX", 64, 32, new(30, 1));
            var clip = session.PlaceTitle(sequence, null, 0, 60, "Test");
            var duration = session.PublishOpenFxProject(sequence);
            if (duration != 2) throw new Exception($"OFX duration {duration}");
            EditorSession.PublishOpenFxTime(.5, duration);
            if (EditorSession.TakeOpenFxSeek() != null) throw new Exception("Unrequested seek");
            // Read the active plug-in state.
            EffectGraph Read() => session.Graph(sequence, clip);
            var node = session.InsertEffect(Read(), type.Id);
            // Sample a pixel after plug-in processing.
            float Pixel()
            {
                var frame = session.RenderAsync(sequence, new(1, 2), 64, 32).GetAwaiter().GetResult();
                if (frame.IsPq) throw new Exception("SDR title signalled as PQ");
                var rgba = frame.Pixels.Span;
                for (int i = 0; i < rgba.Length; i += 4)
                    if (!(Math.Abs(rgba[i] - rgba[0]) < .0001 && Math.Abs(rgba[i + 1] - rgba[0]) < .0001 &&
                        Math.Abs(rgba[i + 2] - rgba[0]) < .0001 && rgba[i + 3] == 1))
                        throw new Exception("Expected a uniform opaque gray OFX result");
                return rgba[0];
            }
            float initial = Pixel();
            session.SetParameter(Read(), node, "gain", -1, "0.25");
            session.SetParameter(Read(), node, "animatedGain", -1, "0.5", new Rational(1, 2));
            var fields = session.Parameters(Read(), node);
            if (fields.Single(f => f.Id == "gain").Value != "0.25" ||
                fields.Single(f => f.Id == "animatedGain").Keys.Single().Value != "0.5" ||
                !(Math.Abs(initial - .735357f) < .0001f && Math.Abs(Pixel() - 1) < .0001))
                throw new Exception($"OFX sRGB gain or keyframe {initial} -> {Pixel()}");
            EditHistory.Undo();
            EditHistory.Undo();
            if (Math.Abs(Pixel() - initial) > .0001) throw new Exception("Undo OFX");
            EditHistory.Redo();
            EditHistory.Redo();
            using var reopened = EditorSession.RestoreOve(session.CaptureOve());
            var seq = reopened.VideoSequences().Single().Id;
            var id = reopened.Tracks(seq).SelectMany(t => t.Blocks).Single(b => b.IsClip).Id;
            var graph = reopened.Graph(seq, id);
            var saved = reopened.Parameters(graph, graph.Effects.Single());
            if (saved.Single(f => f.Id == "gain").Value != "0.25" ||
                saved.Single(f => f.Id == "animatedGain").Keys.Single().Value != "0.5")
                throw new Exception("Lost OFX parameter");
            if (Environment.GetEnvironmentVariable("OAK_TEST_OVERLAY") == "1") CheckOverlay(session, Read, node);
            CheckConcurrentExport(session, sequence);
            session.InsertEffect(Read(), plugin + ".slow");
            CancelSlowExport(session, sequence);
            using var journal = new Oak.Application.RecoveryJournal(session, Path.GetTempPath(), TimeSpan.FromTicks(1));
            var pending = session.RenderAsync(sequence, new(1, 2), 64, 32);
            if (!SpinWait.SpinUntil(() => OpenFxRender.Active is { Fraction: > 0 }, 5000) ||
                OpenFxRender.Active is not { } render || journal.Tick() || !render.Cancel() || render.Cancel())
                throw new Exception("Missing OFX progress or duplicate cancellation");
            try { pending.GetAwaiter().GetResult(); throw new Exception("Not cancelled"); }
            catch (OperationCanceledException) { }
            if (OpenFxRender.Active != null) throw new Exception("Stale progress");
            var retry = session.RenderAsync(sequence, new(1, 1), 64, 32);
            if (!SpinWait.SpinUntil(() => OpenFxRender.Active != null, 5000) || render.Cancel())
                throw new Exception("Stale cancel affected next render");
            retry.GetAwaiter().GetResult();
            if (OpenFxRender.Active != null) throw new Exception("Progress after completion");
            if (!journal.Tick()) throw new Exception("Missed deferred autosave");
            journal.Close(discard: true);
            session.PublishOpenFxProject(null);
            Console.WriteLine("OPENFX_SDK_OK");
        }
        finally
        {
            if (!EngineLifetime.Shutdown()) throw new Exception("OFX shutdown failed");
        }
    }

    /// <summary>Exercise shader-based OpenFX rendering.</summary>
    public static void Shadertoy(string worker)
    {
        try
        {
            EditorSession.EnableOpenFx(worker);
            using var session = EditorSession.Create();
            ulong sequence = session.CreateSequence("GL", 128, 72, new(30, 1));
            var clip = session.PlaceTitle(sequence, null, 0, 60, "Test");
            EditorSession.PublishOpenFxTime(.5, session.PublishOpenFxProject(sequence));
            // Read the effect graph after changing the shader fixture.
            EffectGraph Read() => session.Graph(sequence, clip);
            var node = session.InsertEffect(Read(), "net.sf.openfx.Shadertoy");

            // Compare the rendered result with the expected signal.
            void Check(string color, int channel)
            {
                string shader = "void mainImage(out vec4 pixel, in vec2 uv) { pixel=vec4(" + color + ",1.0); }";
                session.SetParameter(Read(), node, "imageShaderSource", -1, shader);
                var frame = session.RenderAsync(sequence, new(1, 2), 128, 72).GetAwaiter().GetResult();
                var pixels = frame.Pixels.Span;
                if (pixels.Length != 128 * 72 * 4) throw new Exception("Unexpected GL frame size");
                for (int i = 0; i < pixels.Length; i++)
                {
                    float expected = i % 4 == channel || i % 4 == 3 ? 1 : 0;
                    if (!(Math.Abs(pixels[i] - expected) < .0001f))
                        throw new Exception($"Shadertoy {color} component {i} was {pixels[i]}");
                }
            }

            Check("0.0,1.0,0.0", 1);
            Check("0.0,0.0,1.0", 2);
            Console.WriteLine("SHADERTOY_PIXELS_OK");
        }
        finally
        {
            if (!EngineLifetime.Shutdown()) throw new Exception("Shadertoy shutdown failed");
        }
    }

    /// <summary>Verify interactive overlay behavior.</summary>
    private static void CheckOverlay(EditorSession session, Func<EffectGraph> read, ulong ordinary)
    {
        if (session.OpenOverlay(read(), ordinary) != null) throw new Exception("Unexpected custom UI");
        var node = session.InsertEffect(read(), "org.quercus.test-plugin.interact");
        using var overlay = session.OpenOverlay(read(), node) ?? throw new Exception("Missing interact");
        var frame = overlay.Draw(128, 128, 64, 64, .5);
        overlay.Focus(true);
        for (int i = 0; i < frame.Length; i += 4)
        {
            int x = i / 4 % 128, y = i / 4 / 128;
            bool inside = x is >= 20 and < 60 && y is >= 68 and < 108;
            if (!(Math.Abs(frame[i] - (inside ? .9 : .05)) < .0001 &&
                Math.Abs(frame[i + 1] - (inside ? .1 : .05)) < .0001 &&
                Math.Abs(frame[i + 2] - (inside ? .2 : .05)) < .0001 && frame[i + 3] == 1))
                throw new Exception($"Overlay mismatch at {x},{y}");
        }
        try { overlay.Draw(4096, 4096, 1, 1, .5); throw new Exception("Oversized overlay"); }
        catch (ArgumentException) { }
        if (overlay.Pen(double.NaN, 0, false, true)) throw new Exception("Invalid position");
        if (!overlay.Pen(12, 8, true, false) || !overlay.Pen(16, 10, true, true) ||
            !overlay.Pen(16, 10, false, false) || !overlay.Key(97, "a", true) || !overlay.Key(97, "a", false))
            throw new Exception("Overlay input");
        overlay.Idle();
        overlay.Focus(false);
        overlay.Dispose();
        try { overlay.Idle(); throw new Exception("Disposed interact"); }
        catch (ObjectDisposedException) { }
        session.ChangeEffect(read(), node, EditOperation.EffectRemove);
        Console.WriteLine("OPENFX_OVERLAY_OK");
    }

    private sealed class HoldProgress : IProgress<double>, IDisposable
    {
        internal readonly ManualResetEventSlim Started = new();
        internal readonly ManualResetEventSlim Continue = new();
        /// <summary>Receive progress during the plug-in operation.</summary>
        public void Report(double value)
        {
            Started.Set();
            if (!Continue.Wait(10000)) throw new TimeoutException("Preview failed to release export");
        }
        /// <summary>Release resources held by the fixture.</summary>
        public void Dispose() { Started.Dispose(); Continue.Dispose(); }
    }

    /// <summary>Exercise preview and export using the same plug-in.</summary>
    private static void CheckConcurrentExport(EditorSession session, ulong sequence)
    {
        var dir = Directory.CreateTempSubdirectory();
        using var gate = new HoldProgress();
        string file = Path.Combine(dir.FullName, "effect.mp4");
        try
        {
            var export = session.ExportAsync(sequence, file, ExportPreset.H264, true, gate);
            try
            {
                if (!gate.Started.Wait(5000)) throw new Exception("No export progress");
                using var cancel = new CancellationTokenSource();
                var preview = session.RenderAsync(sequence, new(1, 2), 64, 32, cancel.Token);
                if (Task.WaitAny([preview], 150) >= 0 || OpenFxRender.Active != null)
                    throw new Exception("Export progress leaked into preview");
                cancel.Cancel();
                try { preview.GetAwaiter().GetResult(); throw new Exception("Preview not cancelled"); }
                catch (OperationCanceledException) { }
            }
            finally
            {
                gate.Continue.Set();
                export.GetAwaiter().GetResult();
            }
            if (new FileInfo(file).Length == 0) throw new Exception("Preview cancellation stopped export");
            Console.WriteLine("OFX_EXPORT_ISOLATION_OK");
        }
        finally { dir.Delete(true); }
    }

    /// <summary>Cancel an export while the slow fixture is running.</summary>
    private static void CancelSlowExport(EditorSession session, ulong sequence)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(dir.FullName, "slow.mp4");
            using var gate = new HoldProgress();
            using var cancel = new CancellationTokenSource();
            var export = session.ExportAsync(sequence, file, ExportPreset.H264, true, gate, cancel.Token);
            bool started = gate.Started.Wait(5000);
            Thread.Sleep(300);
            cancel.Cancel();
            gate.Continue.Set();
            bool stopped = Task.WaitAny([export], 1500) >= 0;
            try { export.GetAwaiter().GetResult(); throw new Exception("Missing export cancellation"); }
            catch (OperationCanceledException) { }
            if (!started || !stopped || dir.EnumerateFileSystemInfos().Any())
                throw new Exception("Slow plugin export cleanup");
            Console.WriteLine("OFX_EXPORT_CANCEL_OK");
        }
        finally { dir.Delete(true); }
    }
}
