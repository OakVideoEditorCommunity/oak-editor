using Oak.Application;
using Quercus;

internal static class ExchangeChecks
{
    private static void Expect<T>(Action call) where T : Exception
    {
        try { call(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    internal static void Run(string source, string destination)
    {
        try
        {
            using var session = EditorSession.Create();
            Expect<InvalidOperationException>(() => session.ExportTimelineAsync(destination + ".otio"));
            Expect<ArgumentException>(() => EditorSession.ImportTimelineAsync(destination + ".ove"));
            Expect<ArgumentException>(() => session.ExportTimelineAsync(destination + ".xml"));
            Expect<OperationCanceledException>(() => session.ExportTimelineAsync(destination + ".otio", new(true)));
            Expect<OperationCanceledException>(() => EditorSession.ImportTimelineAsync(destination + ".otio", new(true)).GetAwaiter().GetResult());
            File.WriteAllText(destination + ".bad.otio", "{");
            Expect<IOException>(() => EditorSession.ImportTimelineAsync(destination + ".bad.otio").GetAwaiter().GetResult());

            ulong sequence = session.CreateSequence("剪辑", 640, 360, new(30, 1));
            session.Import(Path.GetFullPath(source));
            var footage = session.MediaItems().Single();
            session.SelectSequence(sequence);
            session.PlaceLinked(footage.Id, 5, 30);
            var original = session.RenderAsync(sequence, new(1, 2), 64, 32).GetAwaiter().GetResult();
            var local = Path.Combine(Path.GetDirectoryName(destination)!, "本 地.mkv");
            File.Copy(footage.Path, local);
            foreach (var ext in new[] { ".otio", ".fcpxml" })
            {
                var path = destination + ext;
                session.ExportTimelineAsync(path).GetAwaiter().GetResult();
                Expect<IOException>(() => session.ExportTimelineAsync(path));
                File.WriteAllText(path, "previous timeline");
                session.ExportTimelineAsync(path, replacement: new ExportReplacement(path)).GetAwaiter().GetResult();
                var text = File.ReadAllText(path);
                foreach (var reference in new[] { new Uri(local).AbsoluteUri, Path.GetFileName(local), Uri.EscapeDataString(Path.GetFileName(local)) })
                {
                    var alternate = destination + "-local" + ext;
                    File.WriteAllText(alternate, text.Replace(footage.Path, reference, StringComparison.Ordinal));
                    using var result = EditorSession.ImportTimelineAsync(alternate).GetAwaiter().GetResult();
                    using var linked = result.Open();
                    var item = linked.MediaItems().Single();
                    if (!item.HasAudio || item.Path != local || item.Width != 64)
                        throw new Exception($"Unresolved {reference} in {ext}");
                }
                using var import = EditorSession.ImportTimelineAsync(path).GetAwaiter().GetResult();
                using var doc = import.Open();
                Expect<ObjectDisposedException>(() => import.Open());
                var seq = doc.VideoSequences().Single();
                if (seq.Name != "剪辑" || seq.Width != 640 || seq.Height != 360 ||
                    seq.FrameRate.Numerator != 30 || seq.FrameRate.Denominator != 1)
                    throw new Exception($"Changed sequence format {ext}");
                var media = doc.MediaItems().Single();
                if (media.Path != footage.Path || !media.HasAudio || media.Width != 64)
                    throw new Exception($"Missing streams {ext}");
                var tracks = doc.Tracks(seq.Id).Where(t => t.Blocks.Count != 0).ToArray();
                var video = tracks.Single(t => t.Media == TrackMedia.Video).Blocks.Single();
                var audio = tracks.Single(t => t.Media == TrackMedia.Audio).Blocks.Single();
                if (video.Video?.MediaIn.Numerator != 0 || audio.Audio == null)
                    throw new Exception($"Missing source or shifted in point {ext}");
                foreach (var block in new[] { video, audio })
                    if (FrameTime.Count(block.Start, seq.FrameRate) != 5 || FrameTime.Count(block.End, seq.FrameRate) != 30)
                        throw new Exception($"Changed placement {ext}");
                var frame = doc.RenderAsync(seq.Id, new(1, 2), 64, 32).GetAwaiter().GetResult();
                if (frame.IsPq != original.IsPq || frame.Pixels.Span[0] < .8 || !frame.Pixels.Span.SequenceEqual(original.Pixels.Span) ||
                    doc.MixAsync(seq.Id, 0, 4800).Result.Any(x => x != 0) ||
                    doc.MixAsync(seq.Id, 24000, 4800).Result.Max() < .01)
                    throw new Exception($"Missing picture, sound or silence {ext}");
                doc.ExportAsync(seq.Id, path + ".mp4", ExportPreset.H264, false).GetAwaiter().GetResult();
            }
            Console.WriteLine("EXCHANGE_OK");
        }
        finally { if (!EngineLifetime.Shutdown()) throw new Exception("Exchange shutdown"); }
    }
}
