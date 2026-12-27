using System.Globalization;
using System.Text.Json.Nodes;
using Oak.Application;
using Quercus;

internal static class GenerationChecks
{
    // A fake service returns real encoded media. Keep the native import, frame
    // lookup, placement and undo paths intact, with no network or paid calls.
    /// <summary>Exercise generated media import and placement.</summary>
    public static void Run(string png, string mp4) => SpeechChecks.RunOnEditorThread(async root =>
    {
        AssistantEnvironmentChecks.Run(Directory.CreateDirectory(Path.Combine(root, "environment")).FullName, mp4);
        StillTrimCheck(png, Directory.CreateDirectory(Path.Combine(root, "still-trim")).FullName);
        using var doc = new ProjectDocument(EditorSession.Create(), root);
        doc.Create(new Sequence(0, "AI tools", 64, 32, new Rational(30, 1)));
        var tools = new AutonomousTools(doc, doc.Sequences.Single(), false, false);
        if (tools.OpenAITools().ToJsonString().Contains("generate_image")) throw new Exception("Unexpected generation");
        var p = new GenerationProfile("openai", "https://example.invalid/v1", "demo", "fake-key");
        int submitted = 0;
        string folder = Path.Combine(root, "生成素材");
        var saved = new List<string>();
        bool cancelFolder = true;
        tools.EnableGeneration(new(p, p), root, (profile, request, token) =>
        {
            if (request.Video != (request.Reference != null)) throw new Exception("Wrong reference");
            submitted++;
            return Task.FromResult<byte[]?>(File.ReadAllBytes(request.Video ? mp4 : png));
        }, (frame, token) => Task.FromResult(new AssistantFrame("0", File.ReadAllBytes(png))),
            destination: _ => Task.FromResult<string?>(cancelFolder ? null : folder), saved: saved.Add);
        // Invoke a generation tool with fixture arguments.
        Task<JsonObject> Call(string name, JsonObject args) => tools.CallAsync(name, args);
        try { await Call("generate_image", new() { ["prompt"] = "shot", ["url"] = "file:///test" }); throw new Exception("URL accepted"); }
        catch (System.Text.Json.JsonException) { }
        try { await Call("generate_image", new() { ["prompt"] = "shot" }); throw new Exception("Folder cancellation ignored"); }
        catch (OperationCanceledException) { }
        if (submitted != 0 || Directory.Exists(folder)) throw new Exception("Submitted before selecting a folder");
        cancelFolder = false;
        var chat = new GenerationChat(root);
        using var assistant = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", chat);
        var answer = await assistant.AskAsync("Create and animate a still", true, false, doc.AssistantRead,
            default, extended: true, autonomous: tools);
        if (answer != "Done" || submitted != 2 || doc.Sources.Count != 2 || chat.Video == null)
            throw new Exception("Import failed or leaked a path");
        tools.Call("track_add", new() { ["kind"] = "video" });
        tools.Call("clip_place", new() { ["footage"] = chat.Video, ["start"] = 0, ["end"] = .5 });
        if (!doc.Tracks(doc.Sequences.Single().Id).Any(t => t.Blocks.Any(b => b.IsClip)))
            throw new Exception("Missing generated clip");
        tools.Call("undo", new());
        tools.Call("undo", new());
        tools.Call("undo", new());
        if (doc.Sources.Count != 1) throw new Exception("Generation undo");
        Console.WriteLine("GENERATION_IMPORT_OK");

        var normalChat = new GenerationChat(root, true);
        using var normalAssistant = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", normalChat);
        int accessRequests = 0;
        var permissions = new AssistantPermissions(AssistantGrants.None, (grants, _) =>
        {
            accessRequests++;
            return Task.FromResult(false);
        }, tools);
        var history = new[]
        {
            new AssistantTurn("Earlier generation request", "No generation tools are available.", [], 0)
        };
        int submittedBefore = submitted;
        var normalAnswer = await normalAssistant.AskAsync("Create and animate a still", false, false, doc.AssistantRead,
            default, extended: true, history: history, permissions: permissions);
        if (normalAnswer != "Done" || submitted != submittedBefore + 2 || doc.Sources.Count != 3 ||
            normalChat.Video == null || accessRequests != 0)
            throw new Exception("Normal generation failed or bypassed host approval");
        if (saved.Count != 4 || saved.Any(file => Path.GetDirectoryName(file) != folder || !File.Exists(file)))
            throw new Exception("Wrong generated file or missing save notification");
        Console.WriteLine("GENERATION_NORMAL_OK");
    });

    // A real still in a fresh project stays a single clip when placed past its
    // five-second default, trimmed to 30s and back to 5s, and each write undoes.
    /// <summary>Check that an imported still can be extended.</summary>
    private static void StillTrimCheck(string png, string recovery)
    {
        using var doc = new ProjectDocument(EditorSession.Create(), recovery);
        ulong id = doc.Create(new Sequence(0, "Still trim", 64, 32, new Rational(30, 1)));
        var sequence = doc.Sequences.Single();
        doc.AddTrack(id, TrackMedia.Video);
        doc.Import(Path.GetFullPath(png));
        string footage = doc.Sources.Single().Id.ToString(CultureInfo.InvariantCulture);
        var tools = new AutonomousTools(doc, sequence, false, false);
        if (tools.Call("media_list", new())["footages"]![0]!["still"]?.GetValue<bool>() != true)
            throw new Exception("media_list did not identify a still image");
        long history = EditHistory.Position;
        // Collect the resulting timeline clips.
        TimelineBlock[] Clips() => doc.Tracks(id).SelectMany(t => t.Blocks).Where(b => b.IsClip).ToArray();
        // Compare rational time to a frame index without rounding.
        bool At(Rational time, long frame) =>
            (Int128)time.Numerator * sequence.FrameRate.Numerator ==
            (Int128)frame * time.Denominator * sequence.FrameRate.Denominator;
        var placed = tools.Call("clip_place", new() { ["footage"] = footage, ["start"] = 0d, ["end"] = 12d });
        string clip = placed["clips"]!.AsArray().Single()!.GetValue<string>();
        // Report failed generation invariants.
        void Require(long frames, string step)
        {
            var clips = Clips();
            if (clips.Length != 1 || clips[0].Id.ToString(CultureInfo.InvariantCulture) != clip ||
                !At(clips[0].Start, 0) || !At(clips[0].End, frames))
                throw new Exception($"Still trim {step}: expected one clip ending at frame {frames}");
        }
        Require(360, "place");
        tools.Call("clip_trim", new() { ["clip"] = clip, ["end"] = 30d });
        Require(900, "extend");
        tools.Call("clip_trim", new() { ["clip"] = clip, ["end"] = 5d });
        Require(150, "shorten");
        tools.Call("undo", new());
        Require(900, "undo shorten");
        tools.Call("undo", new());
        Require(360, "undo extend");
        tools.Call("undo", new());
        if (Clips().Length != 0 || EditHistory.Position != history) throw new Exception("Still trim undo place");
        Console.WriteLine("AI_STILL_TRIM_OK");
    }

    private sealed class GenerationChat(string root, bool normal = false) : HttpMessageHandler
    {
        private int round;
        public string? Video { get; private set; }

        /// <summary>Return fixture media through a simulated HTTP response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string text = await request.Content!.ReadAsStringAsync(token);
            if (text.Contains(root) || text.Contains("fake-key")) throw new Exception("Generation secrets leaked");
            var payload = JsonNode.Parse(text)!;
            var names = payload["tools"]!.AsArray().Select(t => (string?)t!["function"]!["name"]).ToArray();
            if (!names.Contains("generate_image") || !names.Contains("generate_video")) throw new Exception("Missing tools");
            var messages = payload["messages"]!.AsArray();
            if (normal)
            {
                if (names.Any(n => n is "clip_place" or "clip_place_linked" or "clip_move" or "clip_trim" or
                    "clip_split" or "clip_delete" or "clip_set" or "clip_slide" or "clip_slip" or "clip_speed"))
                    throw new Exception("Normal generation exposed clip writes");
                if (messages[0]?["role"]?.GetValue<string>() != "system" ||
                    messages[0]!["content"]?.GetValue<string>().Contains("generate_image", StringComparison.Ordinal) != true)
                    throw new Exception("Normal generation guidance missing");
                if (messages[1]?["content"]?.GetValue<string>() != "Earlier generation request" ||
                    messages[2]?["content"]?.GetValue<string>() != "No generation tools are available.")
                    throw new Exception("Normal generation history missing");
            }
            string? previous = round == 0 ? null :
                (string?)JsonNode.Parse((string)messages[^1]!["content"]!)!["footage"];
            var reply = new JsonObject();
            if (round == 2)
            {
                Video = previous;
                reply["content"] = "Done";
            }
            else
            {
                var args = new JsonObject { ["prompt"] = "shot" };
                if (round == 1) { args["footage"] = previous; args["frame"] = 0; }
                reply["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = "call" + round, ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = round == 0 ? "generate_image" : "generate_video",
                        ["arguments"] = args.ToJsonString() }
                });
            }
            round++;
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = reply }) };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString()) };
        }
    }
}
