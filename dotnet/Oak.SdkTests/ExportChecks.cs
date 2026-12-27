using Quercus;

internal static class ExportChecks
{
    private sealed class CancelOnProgress(CancellationTokenSource cancel) : IProgress<double>
    {
        /// <summary>Track progress during the export check.</summary>
        public void Report(double value)
        {
            if (value is not (>= 0 and <= 1)) throw new Exception("Export progress");
            cancel.Cancel();
        }
    }

    /// <summary>Generate a graded test signal.</summary>
    internal static void Ramp(string source, string destination)
    {
        try
        {
            using var session = EditorSession.Create();
            var sequence = session.CreateSequence("Ramp", 4096, 32, new(30, 1));
            session.Import(Path.GetFullPath(source));
            session.SelectSequence(sequence);
            session.PlaceLinked(session.MediaItems().Single().Id, 0, 2);
            session.ExportAsync(sequence, destination, ExportPreset.ProRes, true).GetAwaiter().GetResult();
        }
        finally { if (!EngineLifetime.Shutdown()) throw new Exception("Shutdown after ramp"); }
    }

    /// <summary>Exercise encoding and rendering for export.</summary>
    internal static void Run(string source, string destination, string? proxyFixture)
    {
        try
        {
            using var session = EditorSession.Create();
            ulong empty = session.CreateSequence("empty", 640, 360, new(30, 1));
            var spare = session.CreateSequence("spare", 64, 32, new(30, 1));
            var title = session.PlaceTitle(spare, null, 0, 30, "spare");
            var effect = session.InsertEffect(session.Graph(spare, title), "org.olivevideoeditor.Olive.opacity");
            ulong sequence = session.CreateSequence("output", 640, 360, new(30, 1));
            // Leave a vacant graph slot before the requested sequence.
            session.ChangeEffect(session.Graph(spare, title), effect, EditOperation.EffectRemove);
            session.Import(Path.GetFullPath(source));
            var footage = session.MediaItems().Single();
            session.SelectSequence(sequence);
            session.PlaceLinked(footage.Id, 0, 30);
            session.PlaceTitle(sequence, null, 20, 25, "Oak title");
            // Require the expected export outcome.
            void Expect<T>(Action test) where T : Exception
            {
                try { test(); }
                catch (T) { return; }
                throw new Exception($"Expected {typeof(T)}");
            }
            string video = destination + ".mp4";
            Expect<ArgumentException>(() => session.ExportAsync(sequence, video, ExportPreset.Wave, false));
            Expect<InvalidOperationException>(() => session.ExportAsync(empty, video, ExportPreset.H264, false));
            using var cancel = new CancellationTokenSource();
            Expect<OperationCanceledException>(() => session.ExportAsync(sequence, video, ExportPreset.H264, false,
                new CancelOnProgress(cancel), cancel.Token).GetAwaiter().GetResult());
            Expect<OperationCanceledException>(() => session.ExportAsync(sequence, video, ExportPreset.H264, false, null, cancel.Token));
            if (File.Exists(video)) throw new Exception("Partial export");
            var original = session.ReadCaptions(sequence);
            var captions = original.AddTrack("Titles", "en").Insert(0, 0, 15, "Oak export");
            session.ReplaceCaptions(sequence, original, captions);
            session.ExportAsync(sequence, destination + "-clean.mp4", ExportPreset.H264, false).GetAwaiter().GetResult();
            Expect<ArgumentException>(() => session.ExportAsync(sequence, video, ExportPreset.ProRes, true));
            session.ExportAsync(sequence, destination + ".mov", ExportPreset.ProRes, true).GetAwaiter().GetResult();
            var cut = new ExportSettings(AacKbps: 256, Range: (new Rational(1, 5), new Rational(3, 5)));
            session.ExportAsync(sequence, destination + "-cut.mp4", ExportPreset.H264, true,
                settings: cut).GetAwaiter().GetResult();
            session.ExportAsync(sequence, destination + "-mute.mp4", ExportPreset.H264, false,
                settings: cut with { IncludeAudio = false }).GetAwaiter().GetResult();
            foreach (var preset in new[] { ExportPreset.Hevc, ExportPreset.H264Mkv, ExportPreset.M4a, ExportPreset.Flac })
            {
                Console.WriteLine($"Encoding {preset}");
                session.ExportAsync(sequence, destination + "-" + preset + EditorSession.ExportExtension(preset), preset, false)
                    .GetAwaiter().GetResult();
            }
            var work = session.ExportAsync(sequence, video, ExportPreset.H264, true);
            session.ReplaceCaptions(sequence, captions, original);
            work.GetAwaiter().GetResult();
            Expect<IOException>(() => session.ExportAsync(sequence, video, ExportPreset.H264, true));
            string wave = destination + ".wav";
            File.WriteAllText(wave, "keep");
            var replacement = new ExportReplacement(wave);
            using var stop = new CancellationTokenSource();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = session.ExportAsync(sequence, wave, ExportPreset.Wave, false,
                cancel: stop.Token, start: gate.Task, replacement: replacement);
            stop.Cancel();
            Expect<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
            if (File.ReadAllText(wave) != "keep") throw new Exception("Cancelled export removed original file");
            var held = session.ExportAsync(sequence, wave, ExportPreset.Wave, false, start: gate.Task, replacement: replacement);
            File.WriteAllText(wave, "edited during queue wait");
            gate.SetResult();
            Expect<IOException>(() => held.GetAwaiter().GetResult());
            if (File.ReadAllText(wave) != "edited during queue wait") throw new Exception("Queued job overwrote a changed file");
            session.ExportAsync(sequence, wave, ExportPreset.Wave, false, replacement: new ExportReplacement(wave))
                .GetAwaiter().GetResult();
            Console.WriteLine("EXPORT_REPLACEMENT_OK");
            if (proxyFixture != null)
            {
                var cache = Directory.CreateTempSubdirectory("oak-export-proxy-");
                try
                {
                    session.GenerateProxyAsync(footage.Id, cache.FullName).GetAwaiter().GetResult();
                    var proxy = session.Proxy(footage.Id);
                    if (!proxy.Enabled || proxy.State != ProxyState.Ready ||
                        !Path.GetFullPath(proxy.Path).StartsWith(cache.FullName + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        throw new Exception("Missing private proxy");
                    File.Copy(proxyFixture, proxy.Path, true);
                    // Verify that the preview contains the expected blue frame.
                    void CheckBluePreview()
                    {
                        var frame = session.RenderAsync(sequence, new(1, 30), 640, 360).GetAwaiter().GetResult();
                        var rgb = frame.Pixels.Span;
                        if (!session.Proxy(footage.Id).Enabled || !float.IsFinite(rgb[0]) ||
                            !float.IsFinite(rgb[2]) || rgb[2] <= rgb[0] + .06)
                            throw new Exception("Expected the blue proxy in preview");
                    }
                    CheckBluePreview();
                    session.ExportAsync(sequence, destination + "-proxy.mp4", ExportPreset.H264, false).GetAwaiter().GetResult();
                    session.ExportAsync(sequence, destination + "-proxy.wav", ExportPreset.Wave, false).GetAwaiter().GetResult();
                    CheckBluePreview();
                }
                finally { cache.Delete(true); }
            }
            Console.WriteLine("EXPORT_OK");
        }
        finally { if (!EngineLifetime.Shutdown()) throw new Exception("Shutdown after export"); }
    }
}
