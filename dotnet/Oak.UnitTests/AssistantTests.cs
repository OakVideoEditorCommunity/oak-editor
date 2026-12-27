using Oak.Application;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

public sealed class AssistantTests
{
    private sealed class Stub(Func<JsonNode, string> respond, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        /// <summary>Capture requests and return scripted tool rounds.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("Bearer local-fixture", request.Headers.Authorization!.ToString());
            Assert.Equal("https://example.invalid/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            var data = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            Assert.Equal("fixture", data["model"]!.GetValue<string>());
            string response = respond(data);
            if (data["stream"]?.GetValue<bool>() == true) response = Stream(response);
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }

        /// <summary>Create a response stream from fixture input.</summary>
        private static string Stream(string response)
        {
            var message = JsonNode.Parse(response)!["choices"]![0]!["message"]!.AsObject();
            var delta = new JsonObject();
            if (message["content"] is { } content) delta["content"] = content.DeepClone();
            if (message["tool_calls"] is JsonArray calls)
            {
                var fragments = new JsonArray();
                for (int i = 0; i < calls.Count; i++)
                {
                    var call = calls[i]!.DeepClone().AsObject();
                    call["index"] = i;
                    fragments.Add((JsonNode)call);
                }
                delta["tool_calls"] = fragments;
            }
            var chunk = new JsonObject
            {
                ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta })
            };
            return $"data: {chunk.ToJsonString()}\n\ndata: [DONE]\n\n";
        }
    }

    /// <summary>Initialize a client for the mock endpoint.</summary>
    private static Assistant Open(Stub stub) => new(key => key switch
    {
        "OAK_AI_API_KEY" => " local-fixture ",
        "OAK_AI_BASE_URL" => "https://example.invalid/v1/",
        _ => "fixture"
    }, stub);

    private const string Text = """{"choices":[{"message":{"content":"回复"}}]}""";
    /// <summary>Build a function-call reply.</summary>
    private static string Calls(string name, string args = "{}", int count = 1)
    {
        var calls = new JsonArray();
        for (int i = 0; i < count; i++)
            calls.Add((JsonNode)new JsonObject
            {
                ["id"] = count == 1 ? "a" : $"a{i}", ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args }
            });
        return new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject
            {
                ["message"] = new JsonObject { ["tool_calls"] = calls }
            })
        }.ToJsonString();
    }

    /// <summary>Combine visible content with a tool request.</summary>
    private static string TextAndCall(string text, string name)
    {
        var response = JsonNode.Parse(Calls(name))!;
        response["choices"]![0]!["message"]!["content"] = text;
        return response.ToJsonString();
    }

    /// <summary>Budget text independently of encoded image data.</summary>
    [Fact]
    public async Task StopRetainsCompletedOperationsWithoutRerunningThem()
    {
        var memory = new Assistant.Continuation();
        using var stop = new CancellationTokenSource();
        using var first = Open(new Stub(_ => Calls("project_get_overview")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.AskAsync("inspect", true, false,
            _ => "project-result", stop.Token, toolStatus: (_, done) => { if (done == true) stop.Cancel(); },
            continuation: memory));
        using var next = Open(new Stub(data =>
        {
            string wire = data["messages"]!.ToJsonString();
            Assert.Contains("project_get_overview", wire);
            Assert.Contains("project-result", wire);
            Assert.DoesNotContain("tool_calls", wire);
            return Text;
        }));
        await next.AskAsync("continue", true, false, _ => "new-snapshot", default, continuation: memory);
        using var restricted = Open(new Stub(data =>
        {
            Assert.DoesNotContain("project-result", data.ToJsonString());
            return Text;
        }));
        await restricted.AskAsync("continue", false, false, _ => "", default, continuation: memory);
    }

    [Fact]
    public async Task RecentImagesRespectBudgetAndProviderRetryPreservesPrompt()
    {
        var memory = new Assistant.Continuation();
        memory.Remember(AssistantGrants.AnyFrame, "frame 1", "old-pixels", 1, 100);
        memory.Remember(AssistantGrants.AnyFrame, "frame 2", "new-pixels", 1, 100);
        int attempts = 0;
        using var service = Open(new Stub(data =>
        {
            string wire = data["messages"]!.ToJsonString();
            Assert.Contains("continue", wire);
            Assert.DoesNotContain("old-pixels", wire);
            if (++attempts == 1)
            {
                Assert.Contains("frame 1", wire);
                Assert.Contains("frame 2", wire);
                Assert.Contains("new-pixels", wire);
                return """{"error":{"code":"context_length_exceeded"}}""";
            }
            if (attempts == 2)
            {
                Assert.DoesNotContain("frame 1", wire);
                Assert.Contains("new-pixels", wire);
                return """{"error":{"code":"context_length_exceeded"}}""";
            }
            Assert.DoesNotContain("new-pixels", wire);
            return Text;
        }));
        await service.AskAsync("continue", false, false, _ => "", default, continuation: memory,
            permissions: new AssistantPermissions(AssistantGrants.AnyFrame, (_, _) => Task.FromResult(false), null));
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task ImageEscapingDoesNotConsumeTextBudgetAndHistoryIsComplete()
    {
        var image = Enumerable.Repeat((byte)251, 800000).ToArray();
        using var service = Open(new Stub(data =>
        {
            var messages = data["messages"]!.AsArray();
            Assert.Equal(41, messages.Count);
            for (int i = 0; i < 20; i++)
            {
                Assert.Equal("user", messages[i * 2]!["role"]!.GetValue<string>());
                Assert.Equal(i.ToString(), messages[i * 2]!["content"]!.GetValue<string>());
                Assert.Equal("assistant", messages[i * 2 + 1]!["role"]!.GetValue<string>());
                Assert.Equal($"reply-{i}-{new string('r', 4096)}", messages[i * 2 + 1]!["content"]!.GetValue<string>());
            }
            Assert.Contains(Convert.ToBase64String(image), messages.Last()!["content"]!.AsArray().Last()!["image_url"]!["url"]!.GetValue<string>());
            return Text;
        }));
        var prior = Enumerable.Range(0, 20).Select(i =>
            new AssistantTurn(i.ToString(), $"reply-{i}-{new string('r', 4096)}", [], 0)).ToArray();
        Assert.Equal("回复", await service.AskAsync("next", false, false, _ => "", default,
            history: prior, frames: [new("00:00:00:00", image)]));
    }

    /// <summary>Preserve interrupted dialogue with sanitized tool summaries.</summary>
    [Fact]
    public async Task HistoryIncludesIncompleteTurnsAndSafeToolSummaries()
    {
        using var service = Open(new Stub(data =>
        {
            var messages = data["messages"]!.AsArray();
            Assert.Equal(3, messages.Count);
            Assert.Equal("unfinished question", messages[0]!["content"]!.GetValue<string>());
            Assert.Equal("user", messages[0]!["role"]!.GetValue<string>());
            Assert.Equal("assistant", messages[1]!["role"]!.GetValue<string>());
            string answer = messages[1]!["content"]!.GetValue<string>();
            Assert.Contains("partial answer", answer);
            Assert.Contains("incomplete", answer);
            Assert.Contains("timeline_get (unfinished)", answer);
            Assert.Contains("timeline_split_clip (failed)", answer);
            Assert.Contains("media_list_footage (completed)", answer);
            Assert.Contains("arguments and results omitted", answer);
            Assert.All(messages, message =>
            {
                Assert.NotEqual("tool", message!["role"]!.GetValue<string>());
                Assert.Null(message!["tool_calls"]);
            });
            Assert.Equal("latest question", messages[2]!["content"]!.GetValue<string>());
            return Text;
        }));
        var prior = new[]
        {
            new AssistantTurn("unfinished question", "partial answer",
                ["?timeline_get", "!timeline_split_clip", "media_list_footage"], 0, "pending")
        };
        Assert.Equal("回复", await service.AskAsync("latest question", false, false,
            _ => throw new InvalidOperationException("Historical tools must not run"), default, history: prior));
    }

    /// <summary>Trim earlier turns before the current user request.</summary>
    [Fact]
    public async Task HistoryBudgetOmitsOldestTurnsAndKeepsLatestQuestion()
    {
        using var service = Open(new Stub(data =>
        {
            var messages = data["messages"]!.AsArray();
            Assert.True(messages.Count is > 3 and < 61);
            Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
            Assert.Contains("omitted", messages[0]!["content"]!.GetValue<string>());
            Assert.DoesNotContain(messages, message =>
                message!["content"]?.GetValue<string>().StartsWith("prompt-0-") == true);
            Assert.StartsWith("prompt-29-", messages[^3]!["content"]!.GetValue<string>());
            Assert.StartsWith("answer-29-", messages[^2]!["content"]!.GetValue<string>());
            Assert.Equal("latest question", messages[^1]!["content"]!.GetValue<string>());
            Assert.True(Encoding.UTF8.GetByteCount(data.ToJsonString()) <= 512 * 1024);
            return Text;
        }));
        var prior = Enumerable.Range(0, 30).Select(i => new AssistantTurn(
            $"prompt-{i}-{new string('p', 12000)}", $"answer-{i}-{new string('a', 12000)}", [], 0)).ToArray();
        Assert.Equal("回复", await service.AskAsync("latest question", false, false, _ => "", default, history: prior));
    }

    /// <summary>Retry provider overflow with reduced history.</summary>
    [Fact]
    public async Task ProviderContextRejectionRetriesWithShorterHistory()
    {
        int count = 0;
        using var service = Open(new Stub(data =>
        {
            if (++count == 1) return """{"error":{"code":"context_length_exceeded"}}""";
            var messages = data["messages"]!.AsArray();
            Assert.Contains("old request", messages[0]!["content"]!.GetValue<string>());
            Assert.True(messages[1]!["content"]!.GetValue<string>().Length < 400);
            Assert.Equal("latest", messages[^1]!["content"]!.GetValue<string>());
            return Text;
        }));
        var prior = new[] { new AssistantTurn("old request", new string('a', 5000), [], 0) };
        Assert.Equal("回复", await service.AskAsync("latest", false, false, _ => "", default, history: prior));
        Assert.Equal(2, count);
    }

    /// <summary>Retain the current question even under a small history budget.</summary>
    [Fact]
    public async Task HistoryBudgetNeverDropsLatestQuestion()
    {
        using var service = Open(new Stub(data =>
        {
            var messages = data["messages"]!.AsArray();
            Assert.Equal(4, messages.Count);
            Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
            Assert.Contains("omitted", messages[0]!["content"]!.GetValue<string>());
            Assert.Equal("latest question", messages[^1]!["content"]!.GetValue<string>());
            Assert.Equal("user", messages[^1]!["role"]!.GetValue<string>());
            return Text;
        }));
        var prior = new[] { new AssistantTurn("old question", new string('a', 600 * 1024), [], 0) };
        Assert.Equal("回复", await service.AskAsync("latest question", false, false, _ => "", default, history: prior));
    }

    /// <summary>Compact results without repeating side effects.</summary>
    [Fact]
    public async Task ShorteningToolReceiptDoesNotReplayTheCall()
    {
        int round = 0, executed = 0;
        using var service = Open(new Stub(data =>
        {
            if (++round == 1) return Calls("project_get_overview");
            if (round == 2) return """{"error":{"code":"context_length_exceeded"}}""";
            var receipt = data["messages"]!.AsArray().Last()!;
            Assert.Equal("a", receipt["tool_call_id"]!.GetValue<string>());
            Assert.True(JsonNode.Parse(receipt["content"]!.GetValue<string>())!["truncated"]!.GetValue<bool>());
            return Text;
        }));
        Assert.Equal("回复", await service.AskAsync("test", true, false,
            _ => { executed++; return new string('a', 10000); }, default));
        Assert.Equal(1, executed);
        Assert.Equal(3, round);
    }

    /// <summary>Keep tool provenance when output exceeds the budget.</summary>
    [Fact]
    public async Task OversizedToolResultKeepsReceiptAndReportsInvocation()
    {
        var events = new List<(string, bool?)>();
        int round = 0;
        using var service = Open(new Stub(data =>
        {
            if (++round == 1) return Calls("project_get_overview");
            var receipt = data["messages"]!.AsArray().Last()!;
            Assert.Equal("a", receipt["tool_call_id"]!.GetValue<string>());
            Assert.True(JsonNode.Parse(receipt["content"]!.GetValue<string>())!["truncated"]!.GetValue<bool>());
            return Text;
        }));
        Assert.Equal("回复", await service.AskAsync("test", true, false, _ => new string('字', 200000), default,
            toolStatus: (name, ok) => events.Add((name, ok))));
        Assert.Equal(new (string, bool?)[] { ("project_get_overview", null), ("project_get_overview", true) }, events);
    }

    /// <summary>Reject endpoints outside supported transport policy.</summary>
    [Theory]
    [InlineData("file:///tmp/oak")]
    [InlineData("http://example.invalid")]
    [InlineData("https://user@example.invalid")]
    [InlineData("https://example.invalid/?q=1")]
    [InlineData("https://example.invalid/#part")]
    [InlineData("bad")]
    public void RejectsUnsafeEndpoints(string url) =>
        Assert.Throws<ArgumentException>(() => new Assistant(_ => url));

    /// <summary>Require usable authentication for protected endpoints.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("bad\nkey")]
    public void MissingOrInvalidKey(string? key) =>
        Assert.Throws<InvalidOperationException>(() => new Assistant(k => k == "OAK_AI_API_KEY" ? key : null));

    /// <summary>Keep local credentials out of displayed service text.</summary>
    [Fact]
    public void SupportsLocalEndpointWithoutDisplayingKey()
    {
        using var client = new Assistant(k => k == "OAK_AI_BASE_URL" ? "http://127.0.0.1:8444" : "local-fixture");
        Assert.Equal(8444, client.Endpoint.Port);
        Assert.DoesNotContain("local-fixture", client.ToString());
    }

    /// <summary>Avoid unsolicited project context in ordinary chat.</summary>
    [Fact]
    public async Task ChatDoesNotSendContextByDefault()
    {
        using var client = Open(new(data =>
        {
            Assert.Null(data["tools"]);
            Assert.Single(data["messages"]!.AsArray());
            return Text;
        }));
        Assert.Equal("回复", await client.AskAsync("hello", false, false, _ => throw new Exception(), default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.AskAsync(" ", true, true, _ => "", default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.AskAsync(new string('a', 8193), true, true, _ => "", default));
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.AskAsync("a", true, true, _ => "", new(true)));
    }

    /// <summary>Limit access to the permission supplied.</summary>
    [Theory]
    [InlineData(Assistant.Overview)]
    [InlineData(Assistant.Media)]
    [InlineData(Assistant.Nodes)]
    public async Task GrantsExactlyOneRead(string name)
    {
        int round = 0;
        using var client = Open(new(data =>
        {
            var tool = Assert.Single(data["tools"]!.AsArray())!["function"]!;
            Assert.Equal(name.Replace('.', '_'), tool["name"]!.GetValue<string>());
            Assert.False(tool["parameters"]!["additionalProperties"]!.GetValue<bool>());
            if (name == Assistant.Nodes) Assert.Empty(tool["parameters"]!["properties"]!["batch"]!["items"]!["properties"]!.AsObject());
            if (round++ == 0) return Calls(name);
            var messages = data["messages"]!.AsArray();
            Assert.Equal("a", messages[2]!["tool_call_id"]!.GetValue<string>());
            Assert.Equal(name, messages[2]!["content"]!.GetValue<string>());
            return Text;
        }));
        Assert.Equal("回复", await client.AskAsync("test", name == Assistant.Overview, name == Assistant.Media, n => n, default, nodes: name == Assistant.Nodes));
        Assert.Equal(2, round);
    }

    /// <summary>Reject calls outside the exposed tool catalog.</summary>
    [Theory]
    [InlineData(Assistant.Overview)]
    [InlineData(Assistant.Media)]
    [InlineData(Assistant.Nodes)]
    [InlineData("timeline.add_track")]
    public async Task RefusesUnadvertisedCalls(string name)
    {
        using var client = Open(new(_ => Calls(name)));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.AskAsync("test", false, false, _ => throw new Exception(), default));
    }

    /// <summary>Fail closed on malformed provider output.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{}]}")]
    [InlineData("{\"choices\":[{\"message\":{}}]}")]
    [InlineData("!")]
    public async Task InvalidResponsesFail(string response)
    {
        using var client = Open(new(_ => response));
        await Assert.ThrowsAnyAsync<JsonException>(() => client.AskAsync("test", false, false, _ => "", default));
    }

    /// <summary>Stop invalid catalog queries before sharing results.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"id":"","type":"function"}""")]
    [InlineData("""{"id":"1","type":"function","function":null}""")]
    [InlineData("""{"id":"1","type":"function","function":{"name":"node.list_types"}}""")]
    [InlineData("""{"id":"1","type":"function","function":{"name":"node.list_types","arguments":"[]"}}""")]
    [InlineData("""{"id":"1","type":"other","function":{"name":"node.list_types","arguments":"{}"}}""")]
    public async Task MalformedCatalogRequestsDoNotSendAResult(string call)
    {
        int requests = 0;
        using var client = Open(new(_ =>
        {
            requests++;
            return """{"choices":[{"message":{"tool_calls":[CALL]}}]}""".Replace("CALL", call);
        }));
        await Assert.ThrowsAsync<JsonException>(() =>
            client.AskAsync("list", false, false, _ => "catalog", default, nodes: true));
        Assert.Equal(1, requests);
    }

    /// <summary>Bind deferred tool access to the approved snapshot.</summary>
    [Fact]
    public async Task DelayedCallsSeeOnlyTheGrantedSnapshot()
    {
        string current = "before";
        int calls = 0;
        using var delayed = Open(new(data =>
        {
            current = "after";
            if (++calls <= 2) return Calls(Assistant.Media);
            var history = data["messages"]!.AsArray();
            Assert.Equal("before", history[2]!["content"]!.GetValue<string>());
            Assert.Equal("before", history[4]!["content"]!.GetValue<string>());
            return Text;
        }));
        var reads = new List<string>();
        await delayed.AskAsync("test", false, true, tool => { reads.Add(tool); return current; }, default);
        Assert.Equal([Assistant.Media], reads);
    }

    /// <summary>Stop tool execution without leaking provider diagnostics.</summary>
    [Fact]
    public async Task CancellationStopsToolLoopsAndDoesNotEchoProviderErrors()
    {
        int requests = 0;
        using var loop = Open(new(_ =>
        {
            if (++requests > 8) throw new InvalidOperationException("Tool loop was not cancelled");
            return Calls(Assistant.Media);
        }));
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.AskAsync("test", true, true,
            _ => "{}", cancel.Token, toolStatus: (_, ok) => { if (ok == true && requests == 5) cancel.Cancel(); }));
        Assert.Equal(5, requests);
        using var invalid = Open(new(_ => Calls(Assistant.Overview, "[]")));
        await Assert.ThrowsAsync<JsonException>(() => invalid.AskAsync("test", true, true, _ => "", default));
        using var failure = Open(new(_ => "local-fixture", HttpStatusCode.Forbidden));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => failure.AskAsync("test", false, false, _ => "", default));
        Assert.Equal("HTTP 403", error.Message);
    }

    /// <summary>Require overview context and preserve proposed edit order.</summary>
    [Fact]
    public async Task BatchProposalsAreOrderedAndRequireOverview()
    {
        var proposals = new List<string>();
        int round = 0;
        using var client = Open(new(data =>
        {
            if (round++ == 0)
            {
                var append = data["tools"]![1]!["function"]!;
                Assert.Equal("timeline_add_track", append["name"]!.GetValue<string>());
                Assert.NotNull(append["parameters"]!["properties"]!["batch"]!["items"]!["properties"]!["type"]);
                return Calls(EditProposal.Add, """{"batch":[{"type":"video"},{"type":"audio"}]}""");
            }
            var receipt = JsonNode.Parse(data["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>())!;
            Assert.Equal(2, receipt["results"]!.AsArray().Count);
            Assert.Equal(0, receipt["skipped"]!.GetValue<int>());
            return Text;
        }));
        await client.AskAsync("test", true, false, n => n, default, (_, args) => proposals.Add(args["type"]!.GetValue<string>()));
        Assert.Equal(new[] { "video", "audio" }, proposals);
        using var denied = Open(new(data =>
        {
            Assert.Null(data["tools"]);
            return Calls(EditProposal.Add);
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            denied.AskAsync("test", false, false, n => n, default, (_, _) => proposals.Add("unexpected")));
        Assert.Equal(2, proposals.Count);
    }

    /// <summary>Treat a tool-free final answer as completion.</summary>
    [Fact]
    public async Task ExtendedModeFinishesWhenModelReturnsAToolFreeSummary()
    {
        int requests = 0;
        using var service = Open(new(data =>
        {
            if (++requests > 2) throw new InvalidOperationException("Unexpected request after summary");
            Assert.NotNull(data["tools"]);
            return requests == 1 ? Calls(ExampleMcpTools.ProjectInfo) : Text;
        }));
        Assert.Equal("回复", await service.AskAsync("test", true, false, _ => "{}", default, extended: true));
        Assert.Equal(2, requests);
    }

    /// <summary>Exercise long-running edits past previous call limits.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ToolLoopsCanExceedFormerRoundAndCallBudgets(bool extended)
    {
        int requests = 0;
        using var service = Open(new(_ =>
        {
            if (++requests > 34) throw new InvalidOperationException("Tool loop did not finish");
            return requests == 34 ? Text : Calls(extended ? ExampleMcpTools.ProjectInfo : Assistant.Media, count: 3);
        }));
        int calls = 0;
        string answer = await service.AskAsync("test", true, !extended, _ => "{}", default,
            extended: extended, toolStatus: (_, ok) => { if (ok != null) calls++; });
        Assert.Equal("回复", answer);
        Assert.Equal(34, requests);
        Assert.Equal(99, calls);
        Assert.True(requests - 1 > 32);
        Assert.True(calls > 96);
    }

    /// <summary>Retain visible text separated by tool calls.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinsTextFromEveryModelTurn(bool streamed)
    {
        int requests = 0;
        using var service = Open(new(_ =>
        {
            if (++requests > 4) throw new InvalidOperationException("Unexpected request after final answer");
            return requests switch
            {
                1 => TextAndCall("先检查", Assistant.Media),
                2 => Calls(Assistant.Media),
                3 => TextAndCall("再检查", Assistant.Media),
                _ => Text
            };
        }));
        var deltas = new List<string>();
        string answer = await service.AskAsync("test", false, true, _ => "[]", default,
            delta: streamed ? deltas.Add : null);
        const string expected = "先检查\n\n再检查\n\n回复";
        Assert.Equal(expected, answer);
        Assert.Equal(streamed ? expected : "", string.Concat(deltas));
        Assert.Equal(4, requests);
    }

    /// <summary>Drop old tool requests together with their results.</summary>
    [Fact]
    public async Task ContextCompactsOldRoundsWithoutOrphaningToolReceipts()
    {
        int requests = 0;
        bool compacted = false;
        using var service = Open(new(data =>
        {
            var messages = data["messages"]!.AsArray();
            Assert.Equal("edit", messages[0]!["content"]!.GetValue<string>());
            compacted |= messages.Any(m => m!["content"]?.GetValue<string>().StartsWith("Earlier tool exchanges") == true);
            for (int i = 1; i < messages.Count; i++)
                if (messages[i]!["role"]!.GetValue<string>() == "tool")
                    Assert.Equal(messages[i - 1]!["tool_calls"]![0]!["id"]!.GetValue<string>(),
                        messages[i]!["tool_call_id"]!.GetValue<string>());
            return ++requests <= 12 ? TextAndCall(new string('x', 50000), Assistant.Media) : Text;
        }));
        var result = await service.AskAsync("edit", false, true, _ => "{}", default);
        Assert.True(compacted);
        Assert.Equal(12 * 50002 + 2, result.Length);
    }

    /// <summary>Allow multiple independent reads in a single model turn.</summary>
    [Fact]
    public async Task ExtendedModeCanReadFiveToolsInOneRound()
    {
        int rounds = 0;
        using var service = Open(new(data =>
        {
            if (++rounds > 1)
            {
                Assert.Equal(5, data["messages"]!.AsArray().Count(m => m!["role"]!.GetValue<string>() == "tool"));
                return Text;
            }
            var result = JsonNode.Parse(Calls(ExampleMcpTools.TimelineGet))!;
            var calls = result["choices"]![0]!["message"]!["tool_calls"]!.AsArray();
            for (int i = 0; i < 4; i++)
            {
                var next = calls[0]!.DeepClone();
                next["id"] = $"call{i}";
                calls.Add(next);
            }
            return result.ToJsonString();
        }));
        Assert.Equal("回复", await service.AskAsync("test", true, false, _ => "{}", default, extended: true));
        Assert.Equal(2, rounds);
    }

    /// <summary>Each batch item counts, including across multiple calls in the same response.</summary>
    [Fact]
    public async Task ConfiguredBatchLimitsReachSchemaAndExecution()
    {
        var settings = AiSettings.FromEnvironment(k => k switch
        {
            "OAK_AI_API_KEY" => "local-fixture",
            "OAK_AI_BASE_URL" => "https://example.invalid/v1/",
            _ => "fixture"
        }) with { ToolLimit = 2, FrameLimit = 12 };
        int round = 0, executed = 0;
        using var client = new Assistant(settings, new Stub(body =>
        {
            var messages = body["messages"]!.AsArray();
            var batch = body["tools"]![0]!["function"]!["parameters"]!["properties"]!["batch"]!;
            Assert.Equal(2, (int)batch["maxItems"]!);
            if (++round == 1)
            {
                Assert.Equal(12, messages[0]!["content"]!.AsArray().Count(item => item!["image_url"] != null));
                return Calls("project_get_overview", """{"batch":[{},{}]}""", 2);
            }
            Assert.Equal(2, JsonNode.Parse((string)messages[^2]!["content"]!)!["results"]!.AsArray().Count);
            Assert.True((bool)JsonNode.Parse((string)messages[^1]!["content"]!)!["isError"]!);
            return Text;
        }));
        var frames = Enumerable.Range(0, 15).Select(i => new AssistantFrame(i.ToString(), [(byte)i])).ToArray();
        Assert.Equal("回复", await client.AskAsync("test", true, false, _ => "{}", default,
            frames: frames, toolStatus: (_, success) => { if (success == true) executed++; }));
        Assert.Equal(2, executed);
    }

    /// <summary>Exercise the previous eight MiB threshold and a smaller user-defined limit.</summary>
    [Theory]
    [InlineData(null, 5)]
    [InlineData(8, 3)] // Reserve 512 KiB for text and tool schemas.
    [InlineData(1, 0)]
    public async Task EncodedImagesShareOneBudget(int? budget, int expected)
    {
        var settings = AiSettings.FromEnvironment(k => k switch
        {
            "OAK_AI_API_KEY" => "local-fixture",
            "OAK_AI_BASE_URL" => "https://example.invalid/v1/",
            _ => "fixture"
        });
        Assert.Equal(48, settings.RequestBudgetMiB);
        if (budget.HasValue) settings = settings with { RequestBudgetMiB = budget.Value };
        using var client = new Assistant(settings, new Stub(body =>
        {
            var parts = body["messages"]![0]!["content"]!.AsArray();
            Assert.Equal(expected, parts.Count(p => p!["image_url"] != null));
            return Text;
        }));
        var frames = Enumerable.Repeat(new AssistantFrame("frame", new byte[1_500_000]), 5).ToArray();
        Assert.Equal("回复", await client.AskAsync("test", false, false, _ => "", default, frames: frames));
    }
}
