using System.Globalization;
using System.Text.Json.Nodes;
using Oak.Application;
using Quercus;

internal static class AutonomousChecks
{
    /// <summary>Verify a rough cut produced by assistant tools.</summary>
    public static void RoughCut(string path)
    {
        var root = Directory.CreateTempSubdirectory("oak-rough-cut-");
        try
        {
            using var doc = new ProjectDocument(EditorSession.Create(), root.FullName);
            ulong id = doc.Create(new Sequence(0, "Rough cut", 64, 32, new Rational(30, 1)));
            var seq = doc.Sequences.Single();
            doc.Import(Path.GetFullPath(path));
            ulong item = doc.Sources.Single().Id;
            doc.NewFolder("Rushes");
            ulong folder = doc.BinEntries.Single(b => b.Folder == "Rushes").Id;
            doc.EditBin([item], folder);
            if (doc.BinEntries.Single(b => b.Id == item).Parent != folder) throw new Exception("Missing source in folder");
            var tools = new AutonomousTools(doc, seq, false, true);
            string source = item.ToString(CultureInfo.InvariantCulture);
            var page = tools.Call("media_list", new() { ["offset"] = 0, ["limit"] = 1 });
            var entry = page["footages"]!.AsArray().Single()!.AsObject();
            if (entry["id"]!.GetValue<string>() != source || entry.ContainsKey("path") ||
                tools.Call("media_list", new() { ["offset"] = 1, ["limit"] = 1 })["footages"]!.AsArray().Count != 0)
                throw new Exception("Unplaced bin media missing, duplicated or path exposed");
            CheckFrames(doc, tools, item, source, 12);
            foreach (var kind in new[] { "audio", "video" })
                tools.Call("track_add", new() { ["kind"] = kind });
            tools.Call("clip_place_linked", new() { ["footage"] = source, ["start"] = 0, ["end"] = .8 });
            CheckFrames(doc, tools, seq.Id, null, 3);
            // Read current clips after an assistant edit.
            TimelineBlock[] Clips(TrackMedia kind) => doc.Tracks(id).Where(t => t.Media == kind)
                .SelectMany(t => t.Blocks).Where(b => b.IsClip).OrderBy(b => FrameTime.Count(b.Start, seq.FrameRate)).ToArray();
            // Format the first matching clip ID for a tool argument.
            string Clip(TrackMedia kind) => Clips(kind)[0].Id.ToString(CultureInfo.InvariantCulture);
            string video = Clip(TrackMedia.Video), audio = Clip(TrackMedia.Audio);
            tools.Call("audio_gain", new() { ["clip"] = audio, ["gain"] = .5 });
            tools.Call("audio_pan", new() { ["clip"] = audio, ["pan"] = .25 });
            tools.Call("audio_fades", new() { ["clip"] = audio, ["fade_in"] = .1, ["fade_out"] = .1 });
            var audioResult = tools.Call("audio_get", new() { ["clip"] = audio });
            if (audioResult["pan"]!.GetValue<double>() != .25 || audioResult["gain"]!.GetValue<double>() != .5)
                throw new Exception("Audio edits missing");
            string fx = tools.Call("effect_add", new() { ["clip"] = video,
                ["type_id"] = "org.olivevideoeditor.Olive.transform" })["effect"]!.GetValue<string>();
            tools.Call("effect_set_param", new() { ["clip"] = video, ["effect"] = fx, ["input"] = "pos_in", ["value"] = "4 2" });
            tools.Call("effect_keyframe", new() { ["clip"] = video, ["effect"] = fx, ["input"] = "pos_in",
                ["time"] = .2, ["value"] = "10 5" });
            var fields = tools.Call("effect_params", new() { ["clip"] = video, ["effect"] = fx })["params"]!.AsArray();
            if (fields.Single(f => f!["input"]!.GetValue<string>() == "pos_in")!["key_count"]!.GetValue<int>() == 0)
                throw new Exception("Missing assistant keyframe");
            tools.Call("effect_enable", new() { ["clip"] = video, ["effect"] = fx, ["enabled"] = false });
            tools.Call("effect_remove", new() { ["clip"] = video, ["effect"] = fx });
            if (tools.Call("effect_chain", new() { ["clip"] = video })["effects"]!.AsArray().Count != 0)
                throw new Exception("Assistant effect still present");
            tools.Call("clip_split", new() { ["clip"] = video, ["time"] = .4 });
            if (Clips(TrackMedia.Audio).Length != 2 || Clips(TrackMedia.Video).Length != 2)
                throw new Exception("Assistant lost partner");
            var halves = Clips(TrackMedia.Video);
            var fxId = tools.Call("transition_add", new() { ["previous"] = halves[0].Id.ToString(),
                ["next"] = halves[1].Id.ToString(), ["half"] = .1, ["style"] = "Push" })["transition"]!.GetValue<string>();
            if (!tools.Call("timeline_get", new()).ToJsonString().Contains("Push")) throw new Exception("Missing push");
            tools.Call("transition_remove", new() { ["transition"] = fxId });
            var adjustment = tools.Call("adjustment_add", new() { ["start"] = 0d, ["end"] = .5 })["clip"]!.GetValue<string>();
            if (!Clips(TrackMedia.Video).Any(b => b.Id.ToString() == adjustment && b.IsAdjustment)) throw new Exception("Missing adjustment");
            tools.Call("clip_delete", new() { ["clip"] = adjustment, ["ripple"] = false });
            tools.Call("clip_delete", new() { ["clip"] = Clip(TrackMedia.Video), ["ripple"] = true });
            foreach (var kind in new[] { TrackMedia.Audio, TrackMedia.Video })
                if (Clips(kind).Single().Start.Numerator != 0) throw new Exception("Assistant ripple");
            var track = tools.Call("caption_track_add", new() { ["name"] = "Lyrics" })["track"]!.GetValue<string>();
            var cue = tools.Call("caption_add", new() { ["track"] = track, ["text"] = "Oak", ["start"] = 0, ["end"] = .2 })["cue"]!.GetValue<string>();
            tools.Call("caption_update", new() { ["track"] = track, ["cue"] = cue, ["text"] = "Oak!" });
            if (!tools.Call("captions_list", new()).ToJsonString().Contains("Oak!")) throw new Exception("Missing subtitle");
            tools.Call("caption_delete", new() { ["track"] = track, ["cue"] = cue });
            doc.Undo();
            if (doc.ReadCaptions(id).Tracks.Single().Cues.Single().Text != "Oak!") throw new Exception("Undo subtitle");
            var tracks = doc.Tracks(id);
            var plans = new List<EditProposal>();
            var target = Clip(TrackMedia.Video);
            foreach (long frame in new long[] { 2, 4 })
                plans.Add(EditProposal.Resolve(seq, tracks, EditProposal.Split,
                    new() { ["clip"] = target, ["time"] = frame }, plans));
            for (int i = 0; i < 2; i++)
                plans.Add(EditProposal.Resolve(seq, tracks, EditProposal.Add, new() { ["type"] = "audio" }, plans));
            doc.ApplyProposals(plans, doc.Revision);
            if (Clips(TrackMedia.Video).Length != 3 || doc.Tracks(id).Count != tracks.Count + 2)
                throw new Exception("Incomplete suggestion batch");
            doc.Undo();
            if (Clips(TrackMedia.Video).Length != 1 || doc.Tracks(id).Count != tracks.Count)
                throw new Exception("Partial suggestion undo");
            Console.WriteLine("AUTONOMOUS_ROUGH_CUT_OK");
        }
        finally { root.Delete(true); }
    }

    /// <summary>Exercise autonomous tools against an actual editor session.</summary>
    public static void Run(string root)
    {
        using var document = new ProjectDocument(EditorSession.Create(), root);
        var id = document.Create(new Sequence(0, "Assistant", 640, 360, new Rational(30, 1)));
        var sequence = document.Sequences.Single();
        var tools = new AutonomousTools(document, sequence, false, false);
        var names = tools.OpenAITools().Select(t => t!["function"]!["name"]!.GetValue<string>()).ToArray();
        if (names.Any(n => n.StartsWith("effect_", StringComparison.Ordinal)) ||
            !names.Contains("clip_place") || !names.Contains("clip_place_linked") || !names.Contains("media_list"))
            throw new Exception("Wrong default media or effect permissions");
        // Count video lanes after tool-driven track edits.
        int Lanes() => document.Tracks(id).Count(t => t.Media == TrackMedia.Video);
        // Collect clips for timeline assertions.
        TimelineBlock[] Clips() => document.Tracks(id).SelectMany(t => t.Blocks)
            .Where(b => b.IsClip).OrderBy(b => FrameTime.Count(b.Start, sequence.FrameRate)).ToArray();
        // Convert fixture timings to frame counts.
        long Frames(Rational time) => FrameTime.Count(time, sequence.FrameRate);
        int lanes = Lanes();
        long before = EditHistory.Position;

        // Later calls must resolve IDs against the live sequence, including items
        // that did not exist when the assistant was constructed.
        tools.Call("track_add", new JsonObject { ["kind"] = "video" });
        if (Lanes() != lanes + 1) throw new Exception("Assistant track missing");
        tools.Call("title_add", new JsonObject { ["start"] = 0d, ["end"] = 2d, ["text"] = "Intro" });
        var title = Clips().Single();
        if (Frames(title.Start) != 0 || Frames(title.End) != 60 ||
            document.Title(document.Graph(id, title.Id))?.Text != "Intro")
            throw new Exception("Assistant title mismatch");
        string key = title.Id.ToString(CultureInfo.InvariantCulture);
        long revision = document.Revision;
        try
        {
            tools.Call("clip_split", new JsonObject { ["clip"] = key, ["time"] = -1d });
            throw new Exception("Assistant accepted an invalid cut");
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException) { }
        if (document.Revision != revision || EditHistory.Position != before + 2 || Clips().Length != 1)
            throw new Exception("Rejected cut mutated the project");

        tools.Call("clip_split", new JsonObject { ["clip"] = key, ["time"] = 1d });
        tools.Call("marker_add", new JsonObject { ["time"] = .5d, ["name"] = "Beat" });
        // Check the resulting cut boundaries.
        void CheckCut()
        {
            var clips = Clips();
            var marker = document.Markers(id).Single();
            if (clips.Length != 2 || Frames(clips[0].Start) != 0 || Frames(clips[0].End) != 30 ||
                Frames(clips[1].Start) != 30 || Frames(clips[1].End) != 60 ||
                marker.Label != "Beat" || Frames(marker.Time) != 15 || EditHistory.Position != before + 4)
                throw new Exception("Assistant cut, marker or history mismatch");
        }
        CheckCut();
        document.Undo();
        if (document.Markers(id).Count != 0 || Clips().Length != 2) throw new Exception("Undo marker");
        document.Undo();
        if (Frames(Clips().Single().End) != 60) throw new Exception("Undo cut");
        document.Undo();
        document.Undo();
        if (Lanes() != lanes || Clips().Length != 0 || EditHistory.Position != before)
            throw new Exception("Assistant undo changed existing tracks");
        for (int i = 0; i < 4; i++) document.Redo();
        CheckCut();
        // An external undo and redo invalidates the first prompt even at the same history index.
        try
        {
            tools.Call("track_add", new JsonObject { ["kind"] = "video" });
            throw new Exception("Stale assistant was allowed to edit");
        }
        catch (InvalidOperationException) { }
        CheckCut();
        var safe = new AutonomousTools(document, sequence, false, false);
        safe.Call("track_add", new() { ["kind"] = "audio" });
        safe.Call("undo", new());
        try
        {
            safe.Call("undo", new());
            throw new Exception("Overran undo boundary");
        }
        catch (InvalidOperationException) { }
        CheckCut();
        // Abort after the first confirmed write. No automatic retry or
        // rollback should change the remaining document or earlier history.
        using (var cancel = new CancellationTokenSource())
        {
            var partial = new AutonomousTools(document, sequence, false, false);
            partial.Edited += _ => cancel.Cancel();
            var mock = new Conversation(document.Tracks(sequence.Id).Count);
            using var service = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", mock);
            try
            {
                service.AskAsync("Add intro", true, false, document.AssistantRead, cancel.Token,
                    extended: true, autonomous: partial).GetAwaiter().GetResult();
                throw new Exception("Cancelled run completed");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            if (partial.Applied != 1 || mock.Rounds != 1) throw new Exception("Unexpected edits after stop");
            document.Undo();
            CheckCut();
        }
        var observer = new AutonomousTools(document, sequence, false, false);
        var halves = Clips();
        ulong transition = document.AddTransition(id, halves[0].Id, halves[1].Id, new(3, 30), TransitionStyle.Wipe);
        // Require a visible edit revision change.
        void AssertChange(string kind)
        {
            string value = observer.UserChanges() ?? throw new Exception("No transition notice");
            if (!value.Contains(kind, StringComparison.Ordinal) || value.Contains("Intro", StringComparison.Ordinal))
                throw new Exception($"Invalid change notice: {value}");
        }
        AssertChange("transition_added");
        var info = document.Tracks(id).SelectMany(t => t.Blocks).Single(b => b.Id == transition).Transition!;
        document.EditTransition(id, transition, info with { Style = TransitionStyle.Iris });
        AssertChange("transition_changed");
        document.EditTransition(id, transition, null);
        AssertChange("transition_removed");
        CheckChat(document, sequence);
        CheckUserEdit(document, sequence, false);
        CheckUserEdit(document, sequence, true);
        // Replacing an AI edit at exactly the same history index must not
        // transfer the AI's undo permission to the user's replacement.
        bool active = true;
        var guarded = new AutonomousTools(document, sequence, false, false, () => active);
        guarded.Call("track_add", new() { ["kind"] = "video" });
        long position = EditHistory.Position;
        document.Undo();
        document.AddTrack(sequence.Id, TrackMedia.Audio);
        if (position != EditHistory.Position || guarded.UserChanges() == null || guarded.UserChanges() != null)
            throw new Exception("Same-index external replacement not acknowledged exactly once");
        try
        {
            guarded.Call("undo", new());
            throw new Exception("AI undid user work");
        }
        catch (InvalidOperationException) { }
        if (EditHistory.Position != position) throw new Exception("Manual history changed");
        active = false;
        try
        {
            guarded.UserChanges();
            throw new Exception("Rebound to another sequence");
        }
        catch (InvalidOperationException) { }
        Console.WriteLine("AUTONOMOUS_EDIT_OK");
    }

    /// <summary>Verify handling of concurrent user changes.</summary>
    private static void CheckUserEdit(ProjectDocument document, Sequence sequence, bool preview)
    {
        int tracks = document.Tracks(sequence.Id).Count;
        int markers = document.Markers(sequence.Id).Count;
        var tools = new AutonomousTools(document, sequence, false, false);
        var direct = new AutonomousTools(document, sequence, false, false);
        // Apply an edit outside the assistant.
        void ManualEdit()
        {
            document.AddTrack(sequence.Id, TrackMedia.Audio);
            try
            {
                direct.Call("marker_add", new() { ["time"] = .25, ["name"] = "Direct stale" });
                throw new Exception("Direct call accepted a stale write");
            }
            catch (InvalidOperationException) { }
        }
        // Simulate a concurrent user edit during frame capture.
        Task<AssistantFrame> Capture(AssistantPreview frame, CancellationToken cancel)
        {
            ManualEdit();
            return Task.FromResult(new AssistantFrame("obsolete", [1]));
        }
        var mock = new UserEditConversation(preview, ManualEdit);
        using var service = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", mock);
        var answer = service.AskAsync("Add markers", true, false, document.AssistantRead, default,
            extended: true, autonomous: tools, preview: Capture).GetAwaiter().GetResult();
        var labels = document.Markers(sequence.Id).Select(m => m.Label).ToArray();
        if (answer != "Done" || mock.Rounds != 3 || tools.Applied != 1 || direct.Applied != 0 ||
            document.Tracks(sequence.Id).Count != tracks + 1 || labels.Length != markers + 1 ||
            labels.Contains("Stale") || labels.Contains("Direct stale") || !labels.Contains(preview ? "Fresh preview" : "Fresh"))
            throw new Exception("User edit during autonomous HTTP wait was lost or accepted a stale write");
    }

    /// <summary>Check the outgoing conversation payload.</summary>
    private static void CheckChat(ProjectDocument document, Sequence sequence)
    {
        var tools = new AutonomousTools(document, sequence, false, false);
        var mock = new Conversation(document.Tracks(sequence.Id).Count);
        using var service = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", mock);
        var text = service.AskAsync("Add intro", true, false, document.AssistantRead, default,
            extended: true, autonomous: tools).GetAwaiter().GetResult();
        if (text != "Done" || mock.Rounds != 5 || tools.Applied != 3)
            throw new Exception("Incomplete autonomous conversation");
        var track = document.Tracks(sequence.Id).Single(t => t.Id.ToString(CultureInfo.InvariantCulture) == mock.Track);
        var title = track.Blocks.Single(b => b.IsClip);
        if (document.Title(document.Graph(sequence.Id, title.Id))?.Text != "Opening" ||
            !document.Markers(sequence.Id).Any(m => m.Label == "Start" && m.Time.Numerator == 0))
            throw new Exception("Conversation did not edit the live sequence");
    }

    private sealed class UserEditConversation(bool preview, Action manualEdit) : HttpMessageHandler
    {
        public int Rounds { get; private set; }

        /// <summary>Supply a scripted tool response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = JsonNode.Parse(request.Content!.ReadAsStringAsync(token).GetAwaiter().GetResult())!;
            var messages = payload["messages"]!.AsArray();
            int round = ++Rounds;
            if (round == 1)
            {
                if (!preview) manualEdit();
            }
            else if (round == 2)
            {
                if (preview && (messages.Count(m => (string?)m!["role"] == "tool") != 2 ||
                    messages.ToJsonString().Contains("obsolete"))) throw new Exception("Stale frame or missing receipts");
                string notice = messages[^1]!["content"]!.GetValue<string>();
                if (!notice.Contains("user_edit", StringComparison.Ordinal) ||
                    !notice.Contains("track_added", StringComparison.Ordinal))
                    throw new Exception("Model was not notified about the user track");
            }
            else if (round == 3 && JsonNode.Parse(messages[^1]!["content"]!.GetValue<string>())!["frame"]?.GetValue<int>() != (preview ? 45 : 30))
                throw new Exception("Assistant could not write after the user edit");

            // Construct the fixture tool invocation.
            JsonObject Call(string name, JsonObject args) => new()
            {
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = $"userEdit{round}", ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args.ToJsonString() }
                })
            };
            JsonObject message = round switch
            {
                1 when preview => Call("preview_frame", new() { ["frame"] = 0 }),
                1 => Call("marker_add", new JsonObject { ["time"] = .25, ["name"] = "Stale" }),
                2 => Call("marker_add", new JsonObject { ["time"] = preview ? 1.5 : 1, ["name"] = preview ? "Fresh preview" : "Fresh" }),
                3 => new JsonObject { ["content"] = "Done" },
                _ => throw new Exception("Unexpected user edit conversation round")
            };
            if (round == 1 && preview)
                message["tool_calls"]!.AsArray().Add((JsonNode)new JsonObject
                {
                    ["id"] = "stale", ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = "marker_add", ["arguments"] = """{"time":0.25,"name":"Stale"}""" }
                });
            var body = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = message }) };
            return new HttpResponseMessage { Content = new StringContent(body.ToJsonString()) };
        }
    }

    // Keep the simulated replies synchronous on the native editor thread.
    private sealed class Conversation(int originalTracks) : HttpMessageHandler
    {
        public int Rounds { get; private set; }
        public string? Track { get; private set; }

        /// <summary>Simulate another assistant round trip.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = JsonNode.Parse(request.Content!.ReadAsStringAsync(token).GetAwaiter().GetResult())!;
            var messages = payload["messages"]!.AsArray();
            if (messages[0]!["role"]!.GetValue<string>() != "system" ||
                messages[1]!["content"]!.GetValue<string>() != "Add intro")
                throw new Exception("Missing autonomous instructions");
            // Retrieve a prior message from the request.
            JsonNode Previous() => JsonNode.Parse(messages[^1]!["content"]!.GetValue<string>())!;
            // Prepare the next tool call.
            JsonObject Call(string name, JsonObject args) => new()
            {
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = $"call{Rounds}", ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args.ToJsonString() }
                })
            };
            JsonObject message;
            switch (++Rounds)
            {
                case 1:
                    message = Call("track_add", new JsonObject { ["kind"] = "video" });
                    break;
                case 2:
                    Track = Previous()["track"]!.GetValue<string>();
                    message = Call("timeline_get", new JsonObject());
                    break;
                case 3:
                    var tracks = Previous()["sequences"]![0]!["tracks"]!.AsArray();
                    if (tracks.Count != originalTracks + 1 || !tracks.Any(t => t!["id"]!.GetValue<string>() == Track))
                        throw new Exception("Assistant read a stale timeline");
                    message = Call("title_add", new JsonObject
                    {
                        ["track"] = Track, ["text"] = "Opening", ["start"] = 0, ["end"] = 2
                    });
                    break;
                case 4:
                    message = Call("marker_add", new JsonObject { ["time"] = 0, ["name"] = "Start" });
                    break;
                case 5:
                    message = new JsonObject { ["content"] = "Done" };
                    break;
                default: throw new Exception("Unexpected assistant round");
            }
            var body = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = message }) };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body.ToJsonString()) });
        }
    }

    // Ten source images together exceed 8 MiB after encoding. The last one
    // must still arrive with the oldest evicted and tool receipts preserved.
    /// <summary>Extract image content from a multimodal request.</summary>
    private static byte[] ImagePayload(int index, bool large)
    {
        var bytes = new byte[large ? 700_000 : 1];
        bytes[0] = (byte)index;
        return bytes;
    }

    /// <summary>Check the requested frame batch.</summary>
    private static void CheckFrames(ProjectDocument doc, AutonomousTools tools, ulong viewer, string? source, int count)
    {
        var mock = new FrameConversation(source, count);
        var settings = AiSettings.FromEnvironment(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture");
        using var service = new Assistant(settings with { FrameLimit = count, RequestBudgetMiB = 8 }, mock);
        int seen = 0;
        // Build a preview request for the chosen source.
        Task<AssistantFrame> Preview(AssistantPreview frame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (frame.Viewer != viewer || frame.Index != seen % count || frame.Width <= 0 || frame.Height <= 0 ||
                frame.Rate.Numerator <= 0 || frame.Rate.Denominator <= 0)
                throw new Exception("Unexpected preview source, index or format");
            seen++;
            return Task.FromResult(new AssistantFrame($"frame {frame.Index}", ImagePayload(seen, source != null && seen <= count)));
        }
        // Stop after a real preview and resume on a fresh client without capturing it again.
        var memory = new Assistant.Continuation();
        using var stop = new CancellationTokenSource();
        using var interrupted = new Assistant(settings, new FrameConversation(source, count));
        try
        {
            interrupted.AskAsync("Inspect", true, false, doc.AssistantRead, stop.Token,
                nodes: true, extended: true, autonomous: tools, preview: Preview, continuation: memory,
                toolStatus: (_, done) => { if (done == true) stop.Cancel(); }).GetAwaiter().GetResult();
            throw new Exception("Expected interruption");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        // Reopen from disk as a new application process would, with no shared memory.
        var folder = Directory.CreateTempSubdirectory("oak-preview-chat-");
        try
        {
            AssistantHistory Store() => new(folder.FullName, "preview", settings.Endpoint.AbsoluteUri);
            var turn = new AssistantTurn("Inspect", "", ["preview_frame"], (int)AssistantGrants.AnyFrame, "paused");
            var thread = Store().Append(null, turn);
            Store().Checkpoint(thread.Id, "paused", turn, memory);
            memory = Store().LoadContinuation(thread.Id, settings);
        }
        finally { folder.Delete(true); }
        using var resumed = new Assistant(settings, new ResumeFrame(source));
        if (resumed.AskAsync("Continue", true, false, doc.AssistantRead, default,
            nodes: true, extended: true, autonomous: tools, preview: Preview, continuation: memory)
            .GetAwaiter().GetResult() != "Resumed" || seen != 1)
            throw new Exception("Resume recaptured the frame");
        seen = 0;
        var answer = service.AskAsync("Inspect", true, false, doc.AssistantRead, default,
            nodes: true, extended: true, autonomous: tools, preview: Preview).GetAwaiter().GetResult();
        if (answer != "Checked" || seen != 2 * count) throw new Exception("Incomplete preview conversation");
    }

    private sealed class ResumeFrame(string? source) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            var parts = payload["messages"]!.AsArray()[^1]!["content"]!.AsArray();
            string expected = "data:image/png;base64," + Convert.ToBase64String(ImagePayload(1, source != null));
            if (!parts.Any(p => (string?)p!["image_url"]?["url"] == expected) ||
                !parts.Any(p => (string?)p!["text"] is string text && text.Contains("preview_frame") && text.Contains("frame 0")))
                throw new Exception("Interrupted frame or its location was lost");
            return new HttpResponseMessage { Content = new StringContent("""{"choices":[{"message":{"content":"Resumed"}}]}""") };
        }
    }

    // Request one distinct frame per model turn. Each response must carry
    // the new image, even after the old eight-frame limit would have fired.
    private sealed class FrameConversation(string? source, int count) : HttpMessageHandler
    {
        private int round;

        /// <summary>Serve the frame inspection fixture.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = JsonNode.Parse(request.Content!.ReadAsStringAsync(token).GetAwaiter().GetResult())!;
            var messages = payload["messages"]!.AsArray();
            if (round > 0 && round <= count)
            {
                string url = "data:image/png;base64," + Convert.ToBase64String(ImagePayload(round, source != null));
                if (round == 10 && (messages.Count(m => m!["role"]!.GetValue<string>() == "tool") != 10 ||
                    messages.Count(m => m!["content"] is JsonArray a && a.Any(p => p!["image_url"] != null)) != 8))
                    throw new Exception("Preview history must retain receipts but evict old images");
                if (!messages.Any(m => m!["content"] is JsonArray parts &&
                    parts.Any(p => p!["image_url"]?["url"]?.GetValue<string>() == url)))
                    throw new Exception($"Missing assistant image at round {round}");
            }
            else if (round == count + 3)
            {
                var receipt = JsonNode.Parse(messages[^2]!["content"]!.GetValue<string>())!;
                var parts = messages[^1]!["content"]!.AsArray();
                if (messages.Sum(m => (m!["content"] as JsonArray)?.Count(p => p!["image_url"] != null) ?? 0) != count)
                    throw new Exception("Old previews exceeded the configured image limit");
                if (parts.Count != count * 2 || receipt["results"]!.AsArray().Count != count)
                    throw new Exception("Incomplete frame batch");
                for (int i = 0; i < count; i++)
                    if (receipt["results"]![i]!["frame"]!.GetValue<int>() != i ||
                        parts[2*i+1]!["image_url"]!["url"]!.GetValue<string>() !=
                            "data:image/png;base64," + Convert.ToBase64String(ImagePayload(count + i + 1, false)))
                        throw new Exception("Frame order mismatch");
            }
            else if (round == count + 5)
            {
                var receipt = JsonNode.Parse(messages[^1]!["content"]!.GetValue<string>())!;
                if (receipt["results"]!.AsArray().Count != 2 || receipt["skipped"]!.GetValue<int>() != 1 ||
                    receipt["results"]![1]!["isError"]!.GetValue<bool>() != true)
                    throw new Exception("Incorrect partial batch receipt");
            }
            else if (round > count)
            {
                var last = messages.Last(m => m!["role"]!.GetValue<string>() == "tool");
                if (JsonNode.Parse(last!["content"]!.GetValue<string>())!["isError"]?.GetValue<bool>() != true)
                    throw new Exception("Invalid source or frame was accepted");
            }
            JsonObject message;
            if (round == count + 5)
                message = new JsonObject { ["content"] = "Checked" };
            else
            {
                var args = new JsonObject { ["frame"] = round == count ? int.MaxValue : round % count };
                if (round == count + 1) args["footage"] = "18446744073709551615";
                else if (source != null) args["footage"] = source;
                string name = "preview_frame";
                if (round == count + 2 || round == count + 3)
                {
                    var batch = new JsonArray();
                    for (int i = 0; i < (round == count + 2 ? count : count + 1); i++)
                    {
                        var item = i == 0 ? new JsonObject { ["time"] = 0 } : new JsonObject { ["frame"] = i };
                        if (source != null) item["footage"] = source;
                        batch.Add((JsonNode)item);
                    }
                    args = new JsonObject { ["batch"] = batch };
                }
                if (round == count + 4)
                {
                    name = "timeline_get";
                    args = JsonNode.Parse("""{"batch":[{},{"offset":-1},{}]}""")!.AsObject();
                }
                message = new JsonObject
                {
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["id"] = $"frame{round}", ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args.ToJsonString() }
                    })
                };
            }
            round++;
            var body = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = message }) };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body.ToJsonString()) });
        }
    }
}
