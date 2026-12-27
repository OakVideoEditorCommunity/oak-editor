using Oak.Application;
using Quercus;

internal static class ExchangeChecks
{
    /// <summary>Check an interchange result against expectations.</summary>
    private static void Expect<T>(Action call) where T : Exception
    {
        try { call(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    /// <summary>Exercise timeline exchange through the SDK.</summary>
    internal static void Run(string source, string destination)
    {
        try
        {
            using var session = EditorSession.Create();
            Expect<InvalidOperationException>(() => session.ExportTimelineAsync(destination + ".otio"));
            Expect<ArgumentException>(() => EditorSession.ImportTimelineAsync(destination + ".xml"));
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
            session.CreateSequence("Another sequence", 640, 360, new(30, 1));
            session.SelectSequence(sequence);
            session.Save(destination + ".ove");
            string emptyPath = destination + ".empty.ove";
            using (var empty = EditorSession.Create()) empty.Save(emptyPath);
            var before = session.BinEntries().ToArray();
            using (var empty = EditorSession.ImportTimelineAsync(emptyPath).GetAwaiter().GetResult())
                Expect<InvalidDataException>(() => session.ImportSequences(empty, "Empty"));
            using (var invalid = EditorSession.ImportTimelineAsync(destination + ".ove").GetAwaiter().GetResult())
                Expect<InvalidDataException>(() => session.ImportSequences(invalid, "Invalid", sequence));
            if (!before.SequenceEqual(session.BinEntries()) || session.CurrentSequence != sequence)
                throw new Exception("Rejected import changed the project");
            foreach (var ext in new[] { ".ove", ".otio", ".fcpxml" })
            {
                int count = ext == ".ove" ? 4 : 3;
                ulong parent = session.CreateFolder("Destination");
                using var input = EditorSession.ImportTimelineAsync(destination + ext).GetAwaiter().GetResult();
                ulong bin = session.ImportSequences(input, "Imported", parent);
                var copy = session.VideoSequences().Single(s => s.Id != sequence && s.Name == "剪辑");
                if (session.CurrentSequence != sequence || session.VideoSequences().Count != count ||
                    !session.BinEntries().Any(b => b.Id == bin && b.Parent == parent) ||
                    !session.BinEntries().Any(b => b.Id == copy.Id && b.Parent == bin))
                    throw new Exception($"Wrong imported hierarchy or active sequence {ext}");
                EditHistory.Undo();
                if (session.VideoSequences().Count != 2 || session.MediaItems().Count != 1 ||
                    session.BinEntries().Any(b => b.Id == bin))
                    throw new Exception($"Incomplete import undo {ext}");
                EditHistory.Redo();
                var lane = session.Tracks(sequence).First(t => t.Media == TrackMedia.Video);
                session.PlaceSequence(sequence, copy.Id, lane.Id, 30, 30);
                var nested = session.Tracks(sequence).Single(t => t.Id == lane.Id).Blocks.Last();
                if (session.NestedSequence(nested.Id) != copy.Id)
                    throw new Exception($"Nested sequence missing {ext}");
                session.PlanTrim(sequence, nested.Id, false).Apply(session, 55);
                if (FrameTime.Count(session.SequenceLength(sequence), copy.FrameRate) != 55 ||
                    FrameTime.Count(session.SequenceLength(copy.Id), copy.FrameRate) != 30)
                    throw new Exception($"Trim changed source {ext}");
                var outer = session.RenderAsync(sequence, new(3, 2), 64, 32).GetAwaiter().GetResult();
                if (!outer.Pixels.Span.SequenceEqual(original.Pixels.Span))
                    throw new Exception($"Missing nested picture {ext}");
                if (session.MixAsync(sequence, 72000, 4800).Result.Max() < .01 ||
                    session.MixAsync(sequence, 90000, 2000).Result.Any(x => x != 0))
                    throw new Exception($"Missing or untrimmed nested audio {ext}");
                var inner = session.Tracks(copy.Id).First(t => t.Media == TrackMedia.Video).Blocks.Single();
                session.EditClips(copy.Id, [inner.Id], ClipAction.ToggleEnabled);
                var changed = session.RenderAsync(sequence, new(3, 2), 64, 32).GetAwaiter().GetResult();
                if (changed.Pixels.Span[0] > .01) throw new Exception($"Stale nested output {ext}");
                EditHistory.Undo();
                session.SelectSequence(sequence);
                session.Save(destination + ext + ".nested.ove");
                using (var saved = EditorSession.Open(destination + ext + ".nested.ove"))
                {
                    var host = saved.VideoSequences().Single(s => s.Name == "剪辑" &&
                        FrameTime.Count(saved.SequenceLength(s.Id), s.FrameRate) == 55);
                    var block = saved.Tracks(host.Id).First(t => t.Media == TrackMedia.Video).Blocks.Last();
                    if (saved.NestedSequence(block.Id) == null ||
                        saved.RenderAsync(host.Id, new(3, 2), 64, 32).Result.Pixels.Span[0] < .8 ||
                        saved.MixAsync(host.Id, 72000, 4800).Result.Max() < .01)
                        throw new Exception($"Nested sequence lost on reopen {ext}");
                }
                EditHistory.Undo();
                EditHistory.Undo();
                string merged = destination + ext + ".merged.ove";
                session.Save(merged);
                using var reopened = EditorSession.Open(merged);
                foreach (var seq in reopened.VideoSequences().Where(s => s.Name == "剪辑"))
                {
                    var frame = reopened.RenderAsync(seq.Id, new(1, 2), 64, 32).GetAwaiter().GetResult();
                    if (!frame.Pixels.Span.SequenceEqual(original.Pixels.Span) ||
                        reopened.MixAsync(seq.Id, 24000, 4800).Result.Max() < .01)
                        throw new Exception($"Broken graph after import {ext}");
                }
                if (reopened.VideoSequences().Count != count || reopened.MediaItems().Count != 2)
                    throw new Exception($"Incomplete import redo {ext}");
                EditHistory.Undo();
                EditHistory.Undo();
                if (session.BinEntries().Any(b => b.Id == parent))
                    throw new Exception($"Lost prior history {ext}");
            }
            Console.WriteLine("EXCHANGE_OK");
        }
        finally { if (!EngineLifetime.Shutdown()) throw new Exception("Exchange shutdown"); }
    }
}
