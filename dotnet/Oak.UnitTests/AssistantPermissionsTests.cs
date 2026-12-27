using Oak.Application;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

public sealed class AssistantPermissionsTests
{
    private sealed class FakeTransport(Func<JsonNode, string> respond) : HttpMessageHandler
    {
        /// <summary>Capture permission tool exchanges.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var data = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(data)) };
        }
    }

    /// <summary>Create an assistant backed by the fixture transport.</summary>
    private static Assistant Open(HttpMessageHandler transport) => new(key => key switch
    {
        "OAK_AI_API_KEY" => "local-fixture",
        "OAK_AI_BASE_URL" => "https://example.invalid/v1",
        _ => "fixture"
    }, transport);

    /// <summary>Build a textual model response.</summary>
    private static string Text(string value = "done") => new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = value } })
    }.ToJsonString();

    /// <summary>Prepare a permission tool request.</summary>
    private static string AccessCall(string arguments, string? text = null)
    {
        var message = new JsonObject
        {
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "access", ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = "request_access", ["arguments"] = arguments }
            })
        };
        if (text != null) message["content"] = text;
        return new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = message }) }.ToJsonString();
    }

    /// <summary>Coalesce related requests into one decision.</summary>
    [Fact]
    public async Task BatchCombinesAccessRequestsIntoOneDecision()
    {
        using var transport = new FakeTransport(_ => AccessCall(
            """{"batch":[{"access":"frames"},{"access":"speech"}]}""", "checking"));
        using var assistant = Open(transport);
        int decisions = 0;
        var permissions = new AssistantPermissions(AssistantGrants.None, (grants, _) =>
        {
            Assert.Equal(AssistantGrants.AnyFrame | AssistantGrants.Speech, grants);
            decisions++;
            return Task.FromResult(true);
        }, null);
        await assistant.AskAsync("inspect", false, false, _ => "{}", default,
            extended: true, permissions: permissions);
        Assert.Equal(1, decisions);
    }

    /// <summary>Return precisely the approved capabilities.</summary>
    [Theory]
    [InlineData("frames", AssistantGrants.AnyFrame)]
    [InlineData("project", AssistantGrants.Project)]
    [InlineData("media", AssistantGrants.Media)]
    [InlineData("nodes", AssistantGrants.Nodes)]
    [InlineData("speech", AssistantGrants.Speech)]
    [InlineData("suggest", AssistantGrants.Project | AssistantGrants.Suggest)]
    [InlineData("autonomous", AssistantGrants.Autonomous)]
    [InlineData("frame", AssistantGrants.Frame)]
    [InlineData("shots", AssistantGrants.Shots)]
    public async Task ApprovalRequestsExactGrantsAndReturnsImmediately(string access, AssistantGrants expected)
    {
        int rounds = 0;
        using var transport = new FakeTransport(data =>
        {
            Assert.Equal(1, ++rounds);
            var tool = Assert.Single(data["tools"]!.AsArray())!["function"]!;
            Assert.Equal("request_access", tool["name"]!.GetValue<string>());
            Assert.Equal(
                ["frames", "project", "media", "nodes", "speech", "suggest", "autonomous", "frame", "shots"],
                tool["parameters"]!["properties"]!["access"]!["enum"]!.AsArray()
                    .Select(item => item!.GetValue<string>()).ToArray());
            return AccessCall($"{{\"access\":\"{access}\"}}", "partial");
        });
        using var assistant = Open(transport);
        AssistantGrants requested = AssistantGrants.None;
        int callbacks = 0;
        var permissions = new AssistantPermissions(AssistantGrants.None, (grants, _) =>
        {
            requested = grants;
            callbacks++;
            return Task.FromResult(true);
        }, null);
        string answer = await assistant.AskAsync("inspect", false, false, _ => "{}", default,
            extended: true, permissions: permissions);
        Assert.Equal("partial", answer);
        Assert.Equal(expected, requested);
        Assert.Equal(1, callbacks);
        Assert.Equal(1, rounds);
    }

    /// <summary>Reuse an existing project permission for suggestions.</summary>
    [Fact]
    public async Task SuggestionDoesNotRequestProjectTwice()
    {
        using var transport = new FakeTransport(_ => AccessCall("""{"access":"suggest"}"""));
        using var assistant = Open(transport);
        AssistantGrants requested = AssistantGrants.None;
        var permissions = new AssistantPermissions(AssistantGrants.Project, (grants, _) =>
        {
            requested = grants;
            return Task.FromResult(true);
        }, null);
        Assert.Equal("", await assistant.AskAsync("suggest", false, false, _ => "{}", default,
            extended: true, permissions: permissions));
        Assert.Equal(AssistantGrants.Suggest, requested);
    }

    /// <summary>Let the model recover from refusal through a tool receipt.</summary>
    [Fact]
    public async Task DenialReturnsAToolReceiptAndContinuesTheModelLoop()
    {
        int rounds = 0;
        using var transport = new FakeTransport(data =>
        {
            if (++rounds == 1) return AccessCall("""{"access":"media"}""");
            var receipt = data["messages"]!.AsArray().Single(message =>
                message?["tool_call_id"]?.GetValue<string>() == "access");
            var result = JsonNode.Parse(receipt!["content"]!.GetValue<string>())!;
            Assert.False(result["granted"]!.GetValue<bool>());
            Assert.True(result["isError"]!.GetValue<bool>());
            return Text();
        });
        using var assistant = Open(transport);
        var permissions = new AssistantPermissions(AssistantGrants.None,
            (_, _) => Task.FromResult(false), null);
        Assert.Equal("done", await assistant.AskAsync("inspect", false, false, _ => "{}", default,
            extended: true, permissions: permissions));
        Assert.Equal(2, rounds);
    }

    /// <summary>Avoid prompting for previously granted access.</summary>
    [Fact]
    public async Task AlreadyGrantedAccessDoesNotInvokeTheCallback()
    {
        int rounds = 0;
        int callbacks = 0;
        using var transport = new FakeTransport(data =>
        {
            if (++rounds == 1) return AccessCall("""{"access":"project"}""");
            var receipt = data["messages"]!.AsArray().Single(message =>
                message?["tool_call_id"]?.GetValue<string>() == "access");
            Assert.True(JsonNode.Parse(receipt!["content"]!.GetValue<string>())!["alreadyGranted"]!.GetValue<bool>());
            return Text();
        });
        using var assistant = Open(transport);
        var permissions = new AssistantPermissions(AssistantGrants.Project, (_, _) =>
        {
            callbacks++;
            return Task.FromResult(true);
        }, null);
        Assert.Equal("done", await assistant.AskAsync("inspect", false, false, _ => "{}", default,
            extended: true, permissions: permissions));
        Assert.Equal(0, callbacks);
    }

    /// <summary>Validate permission arguments before prompting.</summary>
    [Theory]
    [InlineData("""{"access":"filesystem"}""")]
    [InlineData("""{"access":"project","extra":true}""")]
    [InlineData("""{}""")]
    public async Task InvalidRequestsNeverReachTheCallback(string arguments)
    {
        int callbacks = 0;
        using var transport = new FakeTransport(_ => AccessCall(arguments));
        using var assistant = Open(transport);
        var permissions = new AssistantPermissions(AssistantGrants.None, (_, _) =>
        {
            callbacks++;
            return Task.FromResult(true);
        }, null);
        await Assert.ThrowsAsync<JsonException>(() => assistant.AskAsync("inspect", false, false,
            _ => "{}", default, extended: true, permissions: permissions));
        Assert.Equal(0, callbacks);
    }

    /// <summary>Keep prior dialogue when injecting permission guidance.</summary>
    [Fact]
    public async Task PermissionGuidancePreservesConversationHistory()
    {
        using var transport = new FakeTransport(data =>
        {
            var messages = data["messages"]!.AsArray();
            Assert.Equal(4, messages.Count);
            Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
            string guidance = messages[0]!["content"]!.GetValue<string>();
            Assert.Contains("request_access", guidance);
            Assert.Contains("never repeat", guidance);
            Assert.Equal("earlier question", messages[1]!["content"]!.GetValue<string>());
            Assert.Equal("earlier answer", messages[2]!["content"]!.GetValue<string>());
            Assert.Equal("latest question", messages[3]!["content"]!.GetValue<string>());
            return Text();
        });
        using var assistant = Open(transport);
        var permissions = new AssistantPermissions(AssistantGrants.None,
            (_, _) => Task.FromResult(false), null);
        var history = new[] { new AssistantTurn("earlier question", "earlier answer", [], 0) };
        Assert.Equal("done", await assistant.AskAsync("latest question", false, false, _ => "{}", default,
            extended: true, history: history, permissions: permissions));
    }
}
