using Oak.Application;
using Quercus;

internal static class MediaPlacementChecks
{
    /// <summary>Mirror nested media and empty bins without turning sidecars into project items.</summary>
    internal static void CheckFolderImport(string mediaFile)
    {
        var temp = Directory.CreateTempSubdirectory("oak-tree-");
        try
        {
            using var doc = new ProjectDocument(EditorSession.Create(), temp.FullName);
            doc.NewFolder("Destination");
            ulong destination = doc.BinEntries.Single().Id;
            string root = temp.CreateSubdirectory("素材").FullName;
            var nested = Directory.CreateDirectory(Path.Combine(root, "Nested"));
            nested.CreateSubdirectory("Empty");
            string filename = Path.GetFileName(mediaFile);
            File.Copy(mediaFile, Path.Combine(root, filename));
            File.Copy(mediaFile, Path.Combine(nested.FullName, filename));
            File.WriteAllText(Path.Combine(root, "notes.txt"), "not media");
            if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(Path.Combine(root, "cycle"), root);
            // Cancel after one native probe. Neither the first clip nor the
            // newly created folders should remain in the bin or undo history.
            var files = new[] { Path.Combine(root, filename), Path.Combine(nested.FullName, filename) };
            void CancelAfterOne(bool tree)
            {
                int seen = 0;
                Task Progress(string path, int done, int total)
                {
                    if (total != (tree ? 0 : 2)) throw new Exception("Incorrect import total");
                    if (done == 1) throw new OperationCanceledException();
                    seen++;
                    return Task.CompletedTask;
                }
                try
                {
                    if (tree) doc.ImportTreeAsync([root], destination, Progress).GetAwaiter().GetResult();
                    else doc.ImportFilesAsync(files, destination, null, null, 0, Progress).GetAwaiter().GetResult();
                    throw new Exception("Ignored import cancellation");
                }
                catch (OperationCanceledException) { }
                if (seen == 0 || doc.BinEntries.Single().Id != destination) throw new Exception("Partial cancelled import");
            }
            CancelAfterOne(false);
            CancelAfterOne(true);
            var before = doc.Revision;
            if (doc.ImportTree([Path.Combine(root, "missing"), Path.Combine(root, "notes.txt")], destination) != (0, 2)
                || doc.Revision != before) throw new Exception("All-skipped import changed the project");
            var result = doc.ImportTree([root, root + Path.DirectorySeparatorChar], destination);
            if (result != (2, OperatingSystem.IsWindows() ? 1 : 2)) throw new Exception("Unexpected import counts");
            var entries = doc.BinEntries;
            ulong top = entries.Single(e => e.Parent == destination && e.Folder == "素材").Id;
            ulong child = entries.Single(e => e.Parent == top && e.Folder == "Nested").Id;
            if (!entries.Any(e => e.Parent == child && e.Folder == "Empty") || doc.Sources.Count != 2)
                throw new Exception("Missing imported folder or media");
            foreach (var item in doc.Sources)
                if (entries.Single(e => e.Id == item.Id).Parent != (Path.GetDirectoryName(item.Path) == root ? top : child))
                    throw new Exception("Wrong media parent");
            doc.Undo();
            if (doc.BinEntries.Single().Id != destination) throw new Exception("Partial folder undo");
            doc.Redo();
            if (doc.BinEntries.Count != entries.Count || doc.Sources.Count != 2) throw new Exception("Partial folder redo");
        }
        finally { temp.Delete(true); }
    }

    /// <summary>Check placement across existing tracks and clip boundaries.</summary>
    internal static void Run(string audioPath, string videoPath)
    {
        var recovery = Directory.CreateTempSubdirectory("oak-media-placement-");
        try
        {
            using var document = new ProjectDocument(EditorSession.Create(), recovery.FullName);
            var imported = document.ImportFiles([audioPath, videoPath], null);
            var audio = imported.Single(item => item.Width == 0);
            var video = imported.Single(item => item.Width > 0);
            ulong sequence = document.Create(new Sequence(0, "Mixed placement", 128, 72, new Rational(30, 1)));
            var format = document.Sequences.Single(item => item.Id == sequence);
            var videoTrack = document.Tracks(format.Id).Single(track => track.Media == TrackMedia.Video && track.Index == 0);
            var audioTrack = document.Tracks(format.Id).Single(track => track.Media == TrackMedia.Audio && track.Index == 0);
            // Compute expected placement length using the source clock for video.
            long Length(Footage item) => FrameTime.Count(item.Width > 0 ?
                FrameTime.SourceLength(item.Length, item.Rate) : item.Length, format.FrameRate);
            long audioLength = Length(audio), videoLength = Length(video);
            // Read the resulting clip arrangement.
            ulong[] Clips() => document.Tracks(format.Id).SelectMany(track => track.Blocks)
                .Where(block => block.IsClip).Select(block => block.Id).Order().ToArray();

            document.PlaceMedia(format, videoTrack.Id, 5,
                [(audio, 0, audioLength), (video, 0, videoLength)]);
            var videoClip = document.Tracks(format.Id).Single(track => track.Id == videoTrack.Id).Blocks.Single(block => block.IsClip);
            var audioClips = document.Tracks(format.Id).Single(track => track.Id == audioTrack.Id).Blocks.Where(block => block.IsClip).ToArray();
            long videoStart = 5 + audioLength;
            if (FrameTime.Count(videoClip.Start, format.FrameRate) != videoStart || audioClips.Length != 2 ||
                FrameTime.Count(audioClips.Single(block => block.FootageId == audio.Id).Start, format.FrameRate) != 5 ||
                FrameTime.Count(audioClips.Single(block => block.FootageId == video.Id).Start, format.FrameRate) != videoStart)
                throw new Exception("Mixed media placement or linked synchronization");
            document.Undo();
            if (Clips().Length != 0) throw new Exception("Mixed placement undo");
            document.Redo();
            if (Clips().Length != 3) throw new Exception("Mixed placement redo");

            // Verify that appending respects track locks.
            void RejectLockedAppend(TimelineTrack track)
            {
                document.SetTrack(track.Id, TrackSwitch.Locked, true);
                long revision = document.Revision, history = EditHistory.Position;
                var before = Clips();
                try
                {
                    Throws<InvalidOperationException>(() => document.Append(format.Id, video, videoStart,
                        checked(videoStart + videoLength)));
                    if (document.Revision != revision || EditHistory.Position != history || !Clips().SequenceEqual(before) ||
                        !document.Tracks(format.Id).Single(item => item.Id == track.Id).Locked)
                        throw new Exception("Locked append changed the document");
                }
                finally { document.SetTrack(track.Id, TrackSwitch.Locked, false); }
            }
            RejectLockedAppend(videoTrack);
            RejectLockedAppend(audioTrack);

            document.SetTrack(videoTrack.Id, TrackSwitch.Locked, true);
            try
            {
                long revision = document.Revision, history = EditHistory.Position;
                var before = Clips();
                Throws<InvalidOperationException>(() => document.PlaceMedia(format, audioTrack.Id, videoStart,
                    [(audio, 0, audioLength), (video, 0, videoLength)]));
                if (document.Revision != revision || EditHistory.Position != history || !Clips().SequenceEqual(before))
                    throw new Exception("Locked mixed append partially committed");
            }
            finally { document.SetTrack(videoTrack.Id, TrackSwitch.Locked, false); }

            long removalHistory = EditHistory.Position;
            var plan = document.BinRemoval([audio.Id]);
            document.RemoveFromBin([audio.Id], plan);
            if (document.Sources.Any(item => item.Id == audio.Id) || Clips().Length != 2 ||
                EditHistory.Position != removalHistory + 1 || !File.Exists(audioPath) || !File.Exists(videoPath))
                throw new Exception("Project-only media removal");
            document.Undo();
            if (!document.Sources.Any(item => item.Id == audio.Id) || Clips().Length != 3 || !File.Exists(audioPath))
                throw new Exception("Media removal undo");
            Console.WriteLine("MEDIA_PLACEMENT_OK");
        }
        finally { recovery.Delete(true); }
    }

    /// <summary>Require the expected placement failure.</summary>
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }
}
