using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

namespace Oak.UnitTests;

public sealed class AssistantReasoningTests
{
    private sealed class CompletionHandler(Func<int, JsonObject, JsonObject> respond) : HttpMessageHandler
    {
        public List<JsonObject> Requests { get; } = [];

        /// <summary>Intercept model responses for stream checks.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            Requests.Add(body);
            var message = respond(Requests.Count - 1, body);
            bool streamed = body["stream"]?.GetValue<bool>() == true;
            string wire;
            if (streamed)
            {
                var delta = message.DeepClone().AsObject();
                if (delta["tool_calls"] is JsonArray calls)
                    for (int i = 0; i < calls.Count; i++) calls[i]!["index"] = i;
                var chunk = new JsonObject
                {
                    ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta })
                };
                wire = $"data: {chunk.ToJsonString()}\n\ndata: [DONE]\n\n";
            }
            else
            {
                wire = new JsonObject
                {
                    ["choices"] = new JsonArray(new JsonObject { ["message"] = message })
                }.ToJsonString();
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(wire, Encoding.UTF8, streamed ? "text/event-stream" : "application/json")
            };
        }
    }

    /// <summary>Open an assistant using the fixture handler.</summary>
    private static Assistant Open(HttpMessageHandler handler) => new(key => key switch
    {
        "OAK_AI_API_KEY" => "local-fixture",
        "OAK_AI_BASE_URL" => "https://example.invalid/v1/",
        _ => "fixture"
    }, handler);

    /// <summary>Deliver reasoning separately from answer text.</summary>
    [Theory]
    [InlineData("thinking", true)]
    [InlineData("reasoning_content", true)]
    [InlineData("reasoning", true)]
    [InlineData("thinking", false)]
    [InlineData("reasoning_content", false)]
    [InlineData("reasoning", false)]
    public async Task EmitsProviderReasoningWithoutMixingItIntoContent(string field, bool streamed)
    {
        var handler = new CompletionHandler((_, _) => new JsonObject
        {
            ["content"] = "正文",
            [field] = "分析过程"
        });
        using var client = Open(handler);
        var reasoning = new List<string>();
        var deltas = new List<string>();
        client.ReasoningReceived += reasoning.Add;
        Action<string>? delta = streamed ? deltas.Add : null;

        string answer = await client.AskAsync("问题", false, false, _ => "", default, delta: delta);

        Assert.Equal("正文", answer);
        Assert.Equal(streamed ? "正文" : "", string.Concat(deltas));
        Assert.Equal(["分析过程"], reasoning);
        Assert.Single(handler.Requests);
    }

    /// <summary>Leave reasoning absent for providers without it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotEmitReasoningWhenProviderOmitsIt(bool streamed)
    {
        var handler = new CompletionHandler((_, _) => new JsonObject { ["content"] = "正文" });
        using var client = Open(handler);
        var reasoning = new List<string>();
        client.ReasoningReceived += reasoning.Add;
        Action<string>? delta = streamed ? _ => { } : null;

        string answer = await client.AskAsync("问题", false, false, _ => "", default, delta: delta);

        Assert.Equal("正文", answer);
        Assert.Empty(reasoning);
        Assert.Single(handler.Requests);
    }

    /// <summary>Ignore empty reasoning fragments.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotEmitEmptyReasoning(bool streamed)
    {
        var handler = new CompletionHandler((_, _) => new JsonObject
        {
            ["content"] = "正文",
            ["thinking"] = "",
            ["reasoning_content"] = "",
            ["reasoning"] = ""
        });
        using var client = Open(handler);
        var reasoning = new List<string>();
        client.ReasoningReceived += reasoning.Add;
        Action<string>? delta = streamed ? _ => { } : null;

        string answer = await client.AskAsync("问题", false, false, _ => "", default, delta: delta);

        Assert.Equal("正文", answer);
        Assert.Empty(reasoning);
    }

    /// <summary>Keep reasoning out of subsequent model input.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotUploadReasoningWithAssistantHistory(bool streamed)
    {
        var handler = new CompletionHandler((round, _) =>
        {
            if (round == 1) return new JsonObject { ["content"] = "完成" };
            return new JsonObject
            {
                ["content"] = "查看",
                ["reasoning_content"] = "内部推理",
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = "call_1",
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = "project_get_overview",
                        ["arguments"] = "{}"
                    }
                })
            };
        });
        using var client = Open(handler);
        var reasoning = new List<string>();
        client.ReasoningReceived += reasoning.Add;
        Action<string>? delta = streamed ? _ => { } : null;

        string answer = await client.AskAsync("总结", true, false,
            name =>
            {
                Assert.Equal(Assistant.Overview, name);
                return "{}";
            }, default, delta: delta);

        Assert.Equal("查看\n\n完成", answer);
        Assert.Equal(["内部推理"], reasoning);
        Assert.Equal(2, handler.Requests.Count);
        var assistant = handler.Requests[1]["messages"]![1]!;
        Assert.Equal("查看", assistant["content"]!.GetValue<string>());
        Assert.Null(assistant["thinking"]);
        Assert.Null(assistant["reasoning_content"]);
        Assert.Null(assistant["reasoning"]);
        Assert.DoesNotContain("内部推理", handler.Requests[1].ToJsonString());
    }
}
