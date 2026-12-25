using Oak.Application;
using Quercus;

internal static class MediaPlacementChecks
{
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
            long Length(Footage item) => FrameTime.Count(item.Width > 0 ?
                FrameTime.SourceLength(item.Length, item.Rate) : item.Length, format.FrameRate);
            long audioLength = Length(audio), videoLength = Length(video);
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

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }
}
