using Quercus;

internal static class TransitionChecks
{
    /// <summary>Exercise transitions across different source kinds.</summary>
    private static void MixedSources(string path)
    {
        // A 160×90 blue PNG keeps the still test independent of external encoders.
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string image = Path.Combine(temp.FullName, "blue.png");
            File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAKAAAABaCAIAAACwpMoFAAAAnklEQVR42u3RAQ0AAAiAMPqX1h76jQS8Gp3OAsACLMACLMACLMCABViABViABViAAQuwAAuwAAuwAAswYAEWYAEWYAEWYMACLMACLMACLMCABViABViABViABRiwAAuwAAuwAAswYAEWYAEWYAEWYMAWABZgARZgARZgAQYswAIswAIswAIMWIAFWIAFWIAFWIABC7AAC7AAC7AAv2oBiCULCaIm3d4AAAAASUVORK5CYII="));
            using var editor = EditorSession.Create();
            ulong movie = editor.Import(path), still = editor.Import(image);
            ulong id = editor.CreateSequence("Mixed transitions", 160, 90, new(30, 1));
            // Insert the video side of a test cut.
            ulong Video(long start) => editor.PlaceVideo(movie, 0, start, start + 12);
            ulong v1 = Video(0);
            var lane = editor.Tracks(id).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
            // Insert a generated title at the cut.
            ulong Title(long start) => editor.PlaceTitle(id, lane.Id, start, start + 12, "I");
            ulong t1 = Title(12), v2 = Video(24);
            // Both internal gaps are real timeline gaps, not transparent generators.
            ulong t2 = Title(48), v3 = Video(72);
            ulong photo = editor.PlaceVideo(still, 0, 84, 96), t3 = Title(96);

            // Render a transition sample.
            float[] Render(int frame) => editor.RenderAsync(id, new(frame, 30), 160, 90)
                .GetAwaiter().GetResult().Pixels.ToArray();
            var text = Render(18);
            // Sample a glyph and a transparent pixel rather than depending on
            // the platform's fallback font, hinting or bearing.
            int ink = -1;
            int clear = -1;
            for (int i = 3; i < text.Length; i += 4)
            {
                if (text[i] > .95f) ink = i;
                if (text[i] < .01f && i / 4 / 160 == 45 && i / 4 % 160 < 50) clear = i;
            }
            if (ink < 0 || clear < 0) throw new Exception("Missing title coverage");
            // Apply a dissolve at the fixture boundary.
            void Dissolve(ulong a, ulong b) =>
                editor.AddTransition(id, a, b, new(4, 30), TransitionStyle.CrossDissolve);
            Dissolve(v1, t1);
            Dissolve(t1, v2);
            Dissolve(v2, 0);
            Dissolve(0, t2);
            Dissolve(t2, 0);
            Dissolve(0, v3);
            Dissolve(v3, photo);
            Dissolve(photo, t3);

            // Compare floating-point samples within tolerance.
            static void Near(float actual, float expected, int frame)
            {
                if (!float.IsFinite(actual) || Math.Abs(actual - expected) > .035f)
                    throw new Exception($"Mixed transition frame {frame}: expected {expected}, got {actual}");
            }
            foreach (int frame in new[] { 12, 24, 96 })
            {
                var pixels = Render(frame);
                Near(pixels[clear], .5f, frame);
                Near(pixels[ink], (1 + text[ink]) / 2, frame);
            }
            foreach (int frame in new[] { 34, 50, 58, 74 })
            {
                var pixels = Render(frame);
                bool title = frame is 50 or 58;
                Near(pixels[clear], title ? 0 : .5f, frame);
                Near(pixels[ink], title ? text[ink] / 2 : .5f, frame);
            }
            // Two opaque sides cannot be distinguished by alpha alone.
            var red = Render(78);
            var blue = Render(90);
            var mix = Render(84);
            int center = (45 * 160 + 80) * 4;
            if (red[center] <= red[center + 2] || blue[center + 2] <= blue[center])
                throw new Exception("Missing video or still");
            Near(mix[center + 3], 1, 84);
            // RenderAsync returns sRGB display samples. Dissolve in the linear
            // working space, so decode the display curve before comparing RGB.
            // Decode an sRGB component to linear light before comparing blends.
            static float Linear(float c) => c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
            foreach (int channel in new[] { center, center + 2 })
                Near(Linear(mix[channel]), (Linear(red[channel]) + Linear(blue[channel])) / 2, 84);
            // Read clips after transition edits.
            TimelineBlock[] Blocks() => editor.Tracks(id).Single(t => t.Id == lane.Id).Blocks.ToArray();
            var original = Blocks();
            var tail = editor.PlanTrim(id, t3, false);
            if (tail.Earliest != 100) throw new Exception("Missing incoming wedge bound");
            tail.Apply(editor, 103);
            var shortened = Blocks().Single(b => b.Id == t3);
            if (shortened.End.Numerator * 30 != 103 * shortened.End.Denominator ||
                !Blocks().Where(b => !b.IsClip).SequenceEqual(original.Where(b => !b.IsClip)))
                throw new Exception("Free title edge disturbed the transition");
            EditHistory.Undo();
            editor.PlanTrim(id, t3, true).Apply(editor, 98);
            if (Blocks().Any(b => b.Transition?.Next == t3)) throw new Exception("Detached seam still active");
            EditHistory.Undo();
            if (!Blocks().SequenceEqual(original)) throw new Exception("Trim failed to restore seam");
            editor.PlanTrim(id, t2, false).Apply(editor, 59);
            var fade = Blocks().Single(b => b.Transition?.Previous == t2);
            if (fade.End.Numerator * 30 != 59 * fade.End.Denominator)
                throw new Exception("Fade did not follow the trimmed edge");
            EditHistory.Undo();
            if (!Blocks().SequenceEqual(original)) throw new Exception("Fade trim undo");
            Console.WriteLine("MIXED_TRANSITIONS_OK");
        }
        finally { temp.Delete(true); }
    }

    /// <summary>Check initial transition durations.</summary>
    private static void DefaultTransitionLengths()
    {
        using var session = EditorSession.Create();
        var sequence = session.CreateSequence("Default transition lengths", 64, 32, new(30, 1));
        var lane = session.Tracks(sequence).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        var clip = session.PlaceTitle(sequence, lane.Id, 0, 4000, "Length");
        long initial = EditHistory.Position;
        session.ClipCommand(sequence, [clip], EditOperation.AddDefaultTransition, "", 1, 60);
        // Read transitions from the active sequence.
        TimelineBlock[] Transitions() => session.Tracks(sequence).Single(t => t.Id == lane.Id)
            .Blocks.Where(b => b.Transition != null).ToArray();
        // Validate transition state after editing.
        void Check()
        {
            var transitions = Transitions();
            if (transitions.Length != 2) throw new Exception("Default free-edge transition count");
            foreach (var block in transitions)
            {
                var info = block.Transition!;
                if (info.Previous != 0 && info.Next != 0) throw new Exception("Unexpected default seam");
                var width = info.Previous == 0 ? info.Right : info.Left;
                if ((Int128)width.Numerator != 60 * (Int128)width.Denominator)
                    throw new Exception("Default free-edge transition did not use the full preference");
            }
        }
        Check();
        if (EditHistory.Position != initial + 1) throw new Exception("Default transition history");
        EditHistory.Undo();
        if (Transitions().Length != 0) throw new Exception("Default transition undo");
        EditHistory.Redo();
        Check();
        Console.WriteLine("DEFAULT_TRANSITION_LENGTHS_OK");
    }

    /// <summary>Exercise removing a track that owns transitions.</summary>
    private static void RemoveTrackWithTransitions(string path)
    {
        using var session = EditorSession.Create();
        var source = session.Import(path);
        var sequence = session.CreateSequence("Remove transitioned track", 64, 32, new(30, 1));
        session.PlaceVideo(source, 0, 0, 12);
        session.PlaceVideo(source, 0, 12, 24);
        // Find the affected track.
        TimelineTrack Lane() => session.Tracks(sequence).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        var clips = Lane().Blocks.Where(b => b.IsClip).Select(b => b.Id).ToArray();
        session.AddTransition(sequence, clips[0], clips[1], new(3, 30), TransitionStyle.Wipe);
        session.AddTransition(sequence, 0, clips[0], new(2, 30), TransitionStyle.Fade);
        var before = Lane().Blocks.ToArray();
        long initial = EditHistory.Position;
        session.SetTrack(Lane().Id, TrackSwitch.Locked, true);
        try { session.RemoveTrack(sequence, Lane().Id); throw new Exception("Locked transitioned track removed"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        ulong id = Lane().Id;
        session.RemoveTrack(sequence, id);
        if (session.Tracks(sequence).Any(t => t.Id == id) || EditHistory.Position != initial + 1)
            throw new Exception("Transitioned track removal");
        EditHistory.Undo();
        if (!Lane().Blocks.SequenceEqual(before)) throw new Exception("Transitioned track removal undo");
        EditHistory.Redo();
        if (session.Tracks(sequence).Any(t => t.Id == id)) throw new Exception("Transitioned track removal redo");
        Console.WriteLine("REMOVE_TRANSITIONED_TRACK_OK");
    }

    /// <summary>Check transition behavior when overwriting source material.</summary>
    private static void SourceOverwriteTransition(string path)
    {
        using var session = EditorSession.Create();
        var source = session.Import(path);
        var sequence = session.CreateSequence("Source overwrite transition", 64, 32, new(30, 1));
        session.PlaceVideo(source, 0, 0, 12);
        session.PlaceVideo(source, 0, 12, 24);
        // Find the overwrite destination.
        TimelineTrack Lane() => session.Tracks(sequence).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        var clips = Lane().Blocks.Select(b => b.Id).ToArray();
        session.AddTransition(sequence, clips[0], clips[1], new(3, 30), TransitionStyle.CrossDissolve);
        var before = Lane().Blocks.ToArray();
        // Place the replacement material.
        void Overwrite(long start, long length, long[] starts, long[] ends)
        {
            long initial = EditHistory.Position;
            session.EditSource(sequence, source, Lane().Id, null, start, length, 0, false);
            // Inspect surviving transition boundaries.
            void Check()
            {
                var blocks = Lane().Blocks;
                if (blocks.Any(b => b.Transition != null) || blocks.Count != starts.Length)
                    throw new Exception("Source overwrite left the old seam transition");
                // Convert fixture timing to frame coordinates.
                long Frame(Rational time) => time.Numerator * 30 / time.Denominator;
                if (!blocks.Select(b => Frame(b.Start)).SequenceEqual(starts) ||
                    !blocks.Select(b => Frame(b.End)).SequenceEqual(ends))
                    throw new Exception("Source overwrite across a seam damaged the surviving clips");
            }
            Check();
            if (EditHistory.Position != initial + 1) throw new Exception("Source overwrite transition history");
            EditHistory.Undo();
            if (!Lane().Blocks.SequenceEqual(before)) throw new Exception("Source overwrite transition undo");
            EditHistory.Redo();
            Check();
            EditHistory.Undo();
            if (!Lane().Blocks.SequenceEqual(before)) throw new Exception("Source overwrite transition restore");
        }
        Overwrite(6, 12, [0, 6, 18], [6, 18, 24]);
        Overwrite(0, 24, [0], [24]);
        Console.WriteLine("SOURCE_OVERWRITE_TRANSITION_OK");
    }

    /// <summary>Exercise transition editing and playback.</summary>
    internal static void Run(string path)
    {
        DefaultTransitionLengths();
        RemoveTrackWithTransitions(path);
        SourceOverwriteTransition(path);
        MixedSources(path);
        using var session = EditorSession.Create();
        var source = session.Import(path);
        var sequence = session.CreateSequence("Transition tests", 64, 32, new(30, 1));
        session.PlaceVideo(source, 0, 0, 12);
        session.PlaceVideo(source, 0, 12, 24);
        // Resolve the lane for this cut.
        TimelineTrack Lane() => session.Tracks(sequence).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        var before = Lane().Blocks.ToArray();
        var clips = Lane().Blocks.Where(b => b.IsClip).Select(b => b.Id).ToArray();
        long initial = EditHistory.Position;
        var id = session.AddTransition(sequence, clips[0], clips[1], new(3, 30), TransitionStyle.Wipe);
        session.PlanMove(sequence, clips).Apply(session, 6);
        if (Lane().Blocks.Single(b => b.Transition != null).Transition?.Style != TransitionStyle.Wipe)
            throw new Exception("Moving a pair lost its transition");
        EditHistory.Undo();
        session.PlanMove(sequence, [clips[1]]).Apply(session, 6);
        if (Lane().Blocks.Any(b => b.Transition != null)) throw new Exception("Dangling transition after move");
        EditHistory.Undo();
        // Read the transition metadata for comparison.
        TransitionInfo Info() => Lane().Blocks.Single(b => b.Id == id).Transition!;
        if (EditHistory.Position != initial + 1 || Info().Style != TransitionStyle.Wipe ||
            Info().Previous != clips[0] || Info().Next != clips[1]) throw new Exception("Transition insertion");
        session.EditTransition(sequence, id, Info() with { Style = TransitionStyle.DipToWhite });
        var pixel = session.RenderAsync(sequence, new(12, 30), 64, 32).GetAwaiter().GetResult().Pixels.Span;
        if (!(pixel[0] >= .98f && pixel[1] >= .98f && pixel[2] >= .98f && pixel[3] >= .98f))
            throw new Exception($"Missing white midpoint {pixel[0]} {pixel[1]} {pixel[2]} {pixel[3]}");
        if (Environment.GetEnvironmentVariable("OAK_TRANSITION_EXPORT") is { } destination)
            session.ExportAsync(sequence, destination, ExportPreset.H264, false).GetAwaiter().GetResult();
        EditHistory.Undo();
        session.EditTransition(sequence, id, Info() with { Left = new(2, 30), Right = new(4, 30), Style = TransitionStyle.Iris });
        var updated = Info();
        if (updated.Style != TransitionStyle.Iris || updated.Left.Numerator * 15 != updated.Left.Denominator ||
            updated.Right.Numerator * 15 != updated.Right.Denominator * 2) throw new Exception("Transition style or length");
        session.EditTransition(sequence, id, null);
        if (!Lane().Blocks.Select(b => (b.Id, b.Start, b.End)).SequenceEqual(before.Select(b => (b.Id, b.Start, b.End)))) throw new Exception("Transition removal damaged clips");
        EditHistory.Undo();
        if (Info() != updated) throw new Exception("Transition removal undo");
        EditHistory.Undo();
        if (Info().Style != TransitionStyle.Wipe) throw new Exception("Transition style undo");
        EditHistory.Undo();
        if (EditHistory.Position != initial || Lane().Blocks.Count != 2) throw new Exception("Transition creation undo");
        foreach (bool head in new[] { true, false })
        {
            id = session.AddTransition(sequence, head ? 0 : clips[1], head ? clips[0] : 0, new(3, 30), TransitionStyle.Fade);
            if (Info().Style != TransitionStyle.Fade || (head ? Info().Left : Info().Right).Numerator != 0)
                throw new Exception("Edge transition");
            session.EditTransition(sequence, id, null);
            if (Lane().Blocks.Count != 2) throw new Exception("Remove edge transition");
            EditHistory.Undo();
            if (Info().Style != TransitionStyle.Fade) throw new Exception("Restore edge transition");
            EditHistory.Undo();
        }
        session.SetTrack(Lane().Id, TrackSwitch.Locked, true);
        try { session.AddTransition(sequence, clips[0], clips[1], new(3, 30), TransitionStyle.Push); throw new Exception("Locked transition"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        session.AddTransition(sequence, clips[0], clips[1], new(2, 30), TransitionStyle.Zoom);
        using var restored = EditorSession.RestoreOve(session.CaptureOve());
        var restoredId = restored.VideoSequences().Single().Id;
        var block = restored.Tracks(restoredId).SelectMany(t => t.Blocks).Single(b => b.Transition != null);
        if (block.Transition!.Style != TransitionStyle.Zoom) throw new Exception("Transition persistence");
        restored.EditTransition(restoredId, block.Id, block.Transition with { Style = TransitionStyle.Slide });
        Console.WriteLine("TRANSITIONS_OK");
    }
}
