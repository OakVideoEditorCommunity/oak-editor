using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using Oak.Application;
using Quercus;

// Exercise the real mixer and model on the same thread-affinity contract as Avalonia.
internal sealed class SpeechChecks : SynchronizationContext
{
    private readonly BlockingCollection<Action> queue = new();
    /// <summary>Dispatch callbacks through the test synchronization context.</summary>
    public override void Post(SendOrPostCallback d, object? state) => queue.Add(() => d(state));
    /// <summary>Exercise transcription from editor media.</summary>
    public static void Run(string model, string recording) => RunOnEditorThread(root => Check(model, recording, root));

    /// <summary>Run session-bound operations on the owning thread.</summary>
    internal static void RunOnEditorThread(Func<string, Task> check)
    {
        var old = Current;
        var pump = new SpeechChecks();
        var root = Directory.CreateTempSubdirectory();
        try
        {
            SetSynchronizationContext(pump);
            var task = check(root.FullName);
            while (!task.IsCompleted)
                if (pump.queue.TryTake(out var action, 100)) action();
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(old); root.Delete(true); }
    }

    /// <summary>Verify the expected speech result.</summary>
    private static async Task Check(string model, string recording, string root)
    {
        using var doc = new ProjectDocument(EditorSession.Create(), root);
        doc.Import(recording);
        var source = doc.Sources.Single();
        var service = new SpeechService(new OakPaths(root, root, root, root, root, root));
        service.Configure(model, "en");
        var result = await service.TranscribeAsync(doc, source.Id, 0, 60, null, default);
        if (result.Length == 0 || !string.Join(" ", result.Select(x => x.Text)).Contains("music", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Expected spoken word music in " + string.Join(" ", result.Select(x => x.Text)));
        var repeated = await service.TranscribeAsync(doc, source.Id, 0, 60, null, default);
        if (!result.SequenceEqual(repeated) || result.Any(x => x.Start < 0 || x.Start >= x.End)) throw new Exception("Transcript changed");
        ulong id = doc.Create(new Sequence(0, "Speech", 640, 360, new Rational(30, 1)));
        if (!doc.Tracks(id).Any(t => t.Media == TrackMedia.Audio)) doc.AddTrack(id, TrackMedia.Audio);
        doc.Append(id, source, 30, 30 + FrameTime.Count(source.Length, new Rational(30, 1)) - 1);
        var mix = await service.TranscribeAsync(doc, id, 1, 60, null, default);
        if (!mix.Any(c => c.Text.Contains("music", StringComparison.OrdinalIgnoreCase)) || mix[0].Start < 1)
            throw new Exception("Mixed transcript missing or shifted");
        var before = doc.ReadCaptions(id);
        var after = before.AddTranscript("Speech", "en", mix.Select(x =>
            ((long)Math.Round(x.Start * 30), (long)Math.Round(x.End * 30), x.Text)));
        doc.ReplaceCaptions(id, before, after);
        if (doc.ReadCaptions(id).Tracks.Last().Cues.Count != mix.Length) throw new Exception("Missing captions");
        doc.Undo();
        if (doc.ReadCaptions(id).Tracks.Count != before.Tracks.Count) throw new Exception("Transcript undo failed");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try
        {
            await service.TranscribeAsync(doc, id, 0, 5, null, stop.Token);
            throw new Exception("Cancelled request completed");
        }
        catch (OperationCanceledException) { }
        foreach (bool enabled in new[] { false, true })
        {
            var tools = new AutonomousTools(doc, doc.Sequences.Single(), false, true)
                { SpeechEnabled = enabled, Speech = service };
            using var assistant = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture",
                new SpeechConversation(enabled, source.Id));
            if (await assistant.AskAsync("Find music", true, false, doc.AssistantRead, default,
                nodes: true, extended: true, autonomous: tools) != "Checked") throw new Exception("Conversation failed");
        }
        Console.WriteLine("SPEECH_OK " + string.Join(" ", result.Select(x => x.Text)));
    }
}

/// <summary>A scripted provider must see tool results, never raw audio or paths.</summary>
internal sealed class SpeechConversation(bool allowed, ulong footage) : HttpMessageHandler
{
    private int step;
    /// <summary>Return the scripted speech service response.</summary>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var payload = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
        var names = payload["tools"]!.AsArray().Select(x => x!["function"]!["name"]!.GetValue<string>()).ToHashSet();
        foreach (string name in new[] { "transcribe_media", "transcribe_sequence", "search_transcripts", "get_transcript", "detect_silence" })
            if (names.Contains(name) != allowed) throw new Exception("Incorrect speech grant: " + name);
        var calls = new (string Name, JsonObject Args)[]
        {
            ("transcribe_media", new() { ["footage"] = footage.ToString() }),
            ("transcribe_sequence", new()),
            ("get_transcript", new() { ["footage"] = footage.ToString() }),
            ("search_transcripts", new() { ["query"] = "music" }),
            ("detect_silence", new()),
            ("transcribe_media", new() { ["footage"] = "18446744073709551615" }),
        };
        if (step > 0)
        {
            var last = payload["messages"]!.AsArray().Last(m => m!["role"]!.GetValue<string>() == "tool");
            var result = last!["content"]!.GetValue<string>();
            if (result.Contains("speech.wav") || result.Contains("data:audio") ||
                (step <= 4 && !result.Contains("music", StringComparison.OrdinalIgnoreCase)) ||
                (step == 5 && (!result.Contains("start") || result.Contains("isError\":true"))) ||
                (step == 6 && JsonNode.Parse(result)!["isError"]?.GetValue<bool>() != true))
                throw new Exception("Unexpected speech response: " + result);
        }
        JsonObject message = new() { ["content"] = "Checked" };
        if (allowed && step < calls.Length)
        {
            var (name, args) = calls[step];
            message = new JsonObject { ["tool_calls"] = new JsonArray(new JsonObject {
                ["type"] = "function", ["id"] = $"speech{step}",
                ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args.ToJsonString() }
            }) };
        }
        step++;
        var body = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = message }) };
        return new HttpResponseMessage { Content = new StringContent(body.ToJsonString()) };
    }
}
