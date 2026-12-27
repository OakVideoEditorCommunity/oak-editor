using Oak.Application;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

public sealed class ExampleMcpTests
{
    private sealed class FakeHandler
    {
        public readonly List<(string Name, JsonObject Arguments)> Calls = [];
        /// <summary>Handle reads against the test project.</summary>
        public JsonObject Read(string name, JsonObject arguments)
        {
            Calls.Add((name, arguments));
            return new JsonObject { ["ok"] = true, ["tool"] = name };
        }
    }

    private sealed class FakeTransport(Func<JsonNode, string> respond) : HttpMessageHandler
    {
        /// <summary>Simulate provider requests without external calls.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("Bearer local-fixture", request.Headers.Authorization!.ToString());
            var data = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(data)) };
        }
    }

    private static readonly string[] Reads =
    [
        ExampleMcpTools.ProjectInfo, ExampleMcpTools.TimelineGet, ExampleMcpTools.MediaList,
        ExampleMcpTools.MarkersList, ExampleMcpTools.EffectTypes, ExampleMcpTools.History
    ];

    /// <summary>Construct an OpenAI-compatible function call.</summary>
    private static string ProviderCall(string name, string arguments, string id) =>
        new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject
            {
                ["message"] = new JsonObject
                {
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["id"] = id, ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments }
                    })
                }
            })
        }.ToJsonString();

    /// <summary>Match tool definitions to live argument schemas.</summary>
    [Fact]
    public void DefinitionsUseOpenAINamesAndCurrentDocumentSchemas()
    {
        var handler = new FakeHandler();
        var tools = new ExampleMcpTools(handler.Read).OpenAITools();
        Assert.Equal(Reads, tools.Select(tool => tool!["function"]!["name"]!.GetValue<string>()).ToArray());
        foreach (var tool in tools)
        {
            var function = tool!["function"]!;
            Assert.Matches("^[A-Za-z0-9_-]{1,64}$", function["name"]!.GetValue<string>());
            Assert.Equal("function", tool["type"]!.GetValue<string>());
            var schema = function["parameters"]!;
            Assert.Equal("object", schema["type"]!.GetValue<string>());
            Assert.False(schema["additionalProperties"]!.GetValue<bool>());
            Assert.False(schema["properties"]!.AsObject().ContainsKey("session"));
        }
        var timeline = tools.Single(tool => tool!["function"]!["name"]!.GetValue<string>() == ExampleMcpTools.TimelineGet);
        Assert.Single(timeline!["function"]!["parameters"]!["properties"]!.AsObject());
    }

    /// <summary>Check compatibility with example proposal names.</summary>
    [Fact]
    public void ProposalAliasesMatchSupportedExampleSchemas()
    {
        var handler = new FakeHandler();
        var tools = new ExampleMcpTools(handler.Read, (_, _) => { }).OpenAITools();
        Assert.Equal(9, tools.Count);
        var expected = Reads.Concat([ExampleMcpTools.TrackAdd, ExampleMcpTools.ClipSplit, ExampleMcpTools.MarkerAdd]);
        Assert.Equal(expected, tools.Select(tool => tool!["function"]!["name"]!.GetValue<string>()));
        foreach (var tool in tools)
            Assert.Matches("^[A-Za-z0-9_-]{1,64}$", tool!["function"]!["name"]!.GetValue<string>());

        var add = tools[6]!["function"]!;
        Assert.Equal("kind", Assert.Single(add["parameters"]!["properties"]!.AsObject()).Key);
        Assert.Equal("kind", Assert.Single(add["parameters"]!["required"]!.AsArray())!.GetValue<string>());
        Assert.Equal(["video", "audio"], add["parameters"]!["properties"]!["kind"]!["enum"]!
            .AsArray().Select(item => item!.GetValue<string>()).ToArray());

        var split = tools[7]!["function"]!;
        Assert.Equal(["clip", "time"], split["parameters"]!["required"]!.AsArray()
            .Select(item => item!.GetValue<string>()).ToArray());
        Assert.Equal("number", split["parameters"]!["properties"]!["time"]!["type"]!.GetValue<string>());

        var marker = tools[8]!["function"]!;
        Assert.Equal("time", Assert.Single(marker["parameters"]!["required"]!.AsArray())!.GetValue<string>());
        Assert.Equal(128, marker["parameters"]!["properties"]!["name"]!["maxLength"]!.GetValue<int>());
    }

    /// <summary>Route read operations to the injected project.</summary>
    [Theory]
    [InlineData(ExampleMcpTools.ProjectInfo)]
    [InlineData(ExampleMcpTools.TimelineGet)]
    [InlineData(ExampleMcpTools.MediaList)]
    [InlineData(ExampleMcpTools.MarkersList)]
    [InlineData(ExampleMcpTools.EffectTypes)]
    [InlineData(ExampleMcpTools.History)]
    public void ReadsDispatchToTheFakeHandler(string name)
    {
        var handler = new FakeHandler();
        var tools = new ExampleMcpTools(handler.Read);
        var args = name == ExampleMcpTools.TimelineGet ? new JsonObject { ["sequence"] = "7" } : new JsonObject();
        var result = tools.Call(name, args);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(name, call.Name);
        Assert.Same(args, call.Arguments);
        Assert.Equal(name, result["tool"]!.GetValue<string>());
    }

    /// <summary>Preserve track media kind during translation.</summary>
    [Fact]
    public void TrackAddTranslatesKindToTheLegacyProposal()
    {
        string? legacy = null;
        JsonObject? translated = null;
        var tools = new ExampleMcpTools(new FakeHandler().Read, (name, args) => { legacy = name; translated = args; });
        var result = tools.Call(ExampleMcpTools.TrackAdd, new JsonObject { ["kind"] = "audio" });
        Assert.Equal(EditProposal.Add, legacy);
        Assert.Equal("audio", translated!["type"]!.GetValue<string>());
        Assert.Single(translated);
        Assert.True(result["proposed"]!.GetValue<bool>());
        Assert.Equal(ExampleMcpTools.TrackAdd, result["tool"]!.GetValue<string>());
        Assert.Contains("not applied", result["note"]!.GetValue<string>());
    }

    /// <summary>Avoid rounding split positions through floating-point frames.</summary>
    [Fact]
    public void ClipSplitTranslatesSecondsToAnExactRational()
    {
        string? legacy = null;
        JsonObject? translated = null;
        var tools = new ExampleMcpTools(new FakeHandler().Read, (name, args) => { legacy = name; translated = args; });
        tools.Call(ExampleMcpTools.ClipSplit, new JsonObject { ["clip"] = "42", ["time"] = 1.5m });
        Assert.Equal(EditProposal.Split, legacy);
        Assert.Equal("42", translated!["clip"]!.GetValue<string>());
        Assert.Equal(3, translated["time"]!["num"]!.GetValue<long>());
        Assert.Equal(2, translated["time"]!["den"]!.GetValue<long>());
        Assert.Equal(2, translated.Count);
    }

    /// <summary>Translate marker timing without losing its label.</summary>
    [Fact]
    public void MarkerAddTranslatesSecondsAndPreservesTheLabel()
    {
        string? legacy = null;
        JsonObject? translated = null;
        var tools = new ExampleMcpTools(new FakeHandler().Read, (name, args) => { legacy = name; translated = args; });
        tools.Call(ExampleMcpTools.MarkerAdd, new JsonObject { ["time"] = 0.25m, ["name"] = "Intro" });
        Assert.Equal(EditProposal.Mark, legacy);
        Assert.Equal(1, translated!["time"]!["num"]!.GetValue<long>());
        Assert.Equal(4, translated["time"]!["den"]!.GetValue<long>());
        Assert.Equal("Intro", translated["name"]!.GetValue<string>());
    }

    /// <summary>Validate timeline arguments before dispatch.</summary>
    [Theory]
    [InlineData("""{"session":"private"}""")]
    [InlineData("""{"sequence":7}""")]
    public void TimelineRejectsArgumentsOutsideItsSchema(string json)
    {
        var handler = new FakeHandler();
        var tools = new ExampleMcpTools(handler.Read);
        Assert.Throws<JsonException>(() => tools.Call(ExampleMcpTools.TimelineGet, JsonNode.Parse(json)!.AsObject()));
        Assert.Empty(handler.Calls);
    }

    /// <summary>Keep invalid edits out of the handler.</summary>
    [Theory]
    [InlineData(ExampleMcpTools.TrackAdd, """{"type":"audio"}""")]
    [InlineData(ExampleMcpTools.TrackAdd, """{"kind":"subtitle"}""")]
    [InlineData(ExampleMcpTools.ClipSplit, """{"clip":"42","time":-1}""")]
    [InlineData(ExampleMcpTools.MarkerAdd, """{"time":1,"color":2}""")]
    public void InvalidProposalsNeverReachTheHandler(string name, string json)
    {
        int proposals = 0;
        var tools = new ExampleMcpTools(new FakeHandler().Read, (_, _) => proposals++);
        Assert.Throws<JsonException>(() => tools.Call(name, JsonNode.Parse(json)!.AsObject()));
        Assert.Equal(0, proposals);
    }

    /// <summary>Exercise a full read and propose exchange.</summary>
    [Fact]
    public async Task AssistantRoundTripUsesFakeReadAndProposalHandlers()
    {
        int round = 0;
        using var transport = new FakeTransport(data =>
        {
            if (round++ == 0)
            {
                Assert.Equal(Reads.Concat([ExampleMcpTools.TrackAdd, ExampleMcpTools.ClipSplit, ExampleMcpTools.MarkerAdd]),
                    data["tools"]!.AsArray().Select(tool => tool!["function"]!["name"]!.GetValue<string>()).ToArray());
                return ProviderCall(ExampleMcpTools.ProjectInfo, "{}", "read");
            }
            if (round == 2) return ProviderCall(ExampleMcpTools.TrackAdd, """{"kind":"video"}""", "proposal");
            var messages = data["messages"]!.AsArray();
            var read = JsonNode.Parse(messages.Single(message => message?["tool_call_id"]?.GetValue<string>() == "read")!
                ["content"]!.GetValue<string>())!;
            Assert.Equal(ExampleMcpTools.ProjectInfo, read["tool"]!.GetValue<string>());
            var proposed = JsonNode.Parse(messages.Single(message => message?["tool_call_id"]?.GetValue<string>() == "proposal")!
                ["content"]!.GetValue<string>())!;
            Assert.True(proposed["proposed"]!.GetValue<bool>());
            Assert.Equal("not applied; awaiting confirmation", proposed["note"]!.GetValue<string>());
            return """{"choices":[{"message":{"content":"done"}}]}""";
        });
        using var assistant = new Assistant(key => key switch
        {
            "OAK_AI_API_KEY" => "local-fixture",
            "OAK_AI_BASE_URL" => "https://example.invalid/v1",
            _ => "fixture"
        }, transport);
        var handler = new FakeHandler();
        string? legacy = null;
        JsonObject? translated = null;
        Assert.Equal("done", await assistant.AskAsync("inspect", true, true,
            name => handler.Read(name, new JsonObject()).ToJsonString(), default,
            (name, args) => { legacy = name; translated = args; }, nodes: true, extended: true));
        Assert.Equal(Reads, handler.Calls.Select(c => c.Name).ToArray());
        Assert.Equal(EditProposal.Add, legacy);
        Assert.Equal("video", translated!["type"]!.GetValue<string>());
        Assert.Equal(3, round);
    }

    /// <summary>Exclude unknown or unavailable operations.</summary>
    [Fact]
    public void UnavailableAndUnknownToolsDoNotCallHandlers()
    {
        var handler = new FakeHandler();
        int proposals = 0;
        var readOnly = new ExampleMcpTools(handler.Read);
        Assert.Throws<InvalidDataException>(() => readOnly.Call(ExampleMcpTools.TrackAdd,
            new JsonObject { ["kind"] = "audio" }));
        Assert.DoesNotContain(readOnly.OpenAITools(), tool =>
            tool!["function"]!["name"]!.GetValue<string>() == ExampleMcpTools.TrackAdd);
        Assert.Throws<InvalidDataException>(() => new ExampleMcpTools(handler.Read, (_, _) => proposals++)
            .Call("project_save"));
        Assert.Empty(handler.Calls);
        Assert.Equal(0, proposals);
    }

    /// <summary>Keep grants scoped to the intended tools.</summary>
    [Theory]
    [InlineData(true, false, false, "media_list", 4)]
    [InlineData(false, true, false, "timeline_get", 1)]
    [InlineData(false, false, true, "markers_list", 1)]
    [InlineData(false, false, false, "history", 0)]
    [InlineData(true, true, true, "clip_split", 6)]
    [InlineData(true, true, true, "project_save", 6)]
    public async Task GrantsDoNotLeakAcrossToolGroups(bool overview, bool media, bool nodes, string denied, int expected)
    {
        var reads = new List<string>();
        using var assistant = new Assistant(k => k == "OAK_AI_API_KEY" ? "local-fixture" : null,
            new FakeTransport(body =>
            {
                Assert.Equal(expected, body["tools"]?.AsArray().Count ?? 0);
                return ProviderCall(denied, "{}", "unauthorized");
            }));
        await Assert.ThrowsAsync<InvalidDataException>(() => assistant.AskAsync("scope", overview, media,
            name => { reads.Add(name); return "{}"; }, default, nodes: nodes, extended: true));
        Assert.Equal(expected, reads.Count);
        Assert.DoesNotContain(denied, reads);
    }

    /// <summary>Use the original sequence snapshot for deferred reads.</summary>
    [Fact]
    public async Task SequenceFilterOnlyUsesTheSnapshotTakenAtSend()
    {
        int requests = 0;
        string snapshot = """{"sequences":[{"id":"3"},{"id":"4"}]}""";
        using var assistant = new Assistant(k => k == "OAK_AI_API_KEY" ? "local-fixture" : null,
            new FakeTransport(body =>
            {
                if (requests++ == 0)
                {
                    snapshot = """{"sequences":[]}""";
                    return ProviderCall("timeline_get", """{"sequence":"4"}""", "timeline");
                }
                var receipt = body["messages"]!.AsArray().Single(message =>
                    message?["tool_call_id"]?.GetValue<string>() == "timeline");
                var json = receipt!["content"]!.GetValue<string>();
                var item = Assert.Single(JsonNode.Parse(json)!["sequences"]!.AsArray());
                Assert.Equal("4", item!["id"]!.GetValue<string>());
                return """{"choices":[{"message":{"content":"ok"}}]}""";
            }));
        Assert.Equal("ok", await assistant.AskAsync("current", true, false,
            name => name == ExampleMcpTools.TimelineGet ? snapshot : "{}", default, extended: true));
        Assert.Equal(2, requests);
    }
}
