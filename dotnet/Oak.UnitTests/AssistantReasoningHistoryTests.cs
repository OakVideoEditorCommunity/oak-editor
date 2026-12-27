using Oak.Application;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

public sealed class AssistantReasoningHistoryTests : IDisposable
{
    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string Payload { get; private set; } = "";

        /// <summary>Serve reasoning-bearing fixture responses.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Payload = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"current answer"}}]}""",
                    Encoding.UTF8, "application/json")
            };
        }
    }

    private readonly string root = Path.Combine(Path.GetTempPath(),
        "oak-reasoning-history-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>Discard the temporary history directory.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Create a scoped reasoning history store.</summary>
    private AssistantHistory History() => new(root, "project", "https://example.invalid/v1");

    /// <summary>Round-trip returned reasoning through partial saves.</summary>
    [Fact]
    public void ReasoningSurvivesCheckpointsAndHistoryRestore()
    {
        var history = History();
        var draft = new AssistantTurn("prompt", "", [], 0, "draft", "first thought");
        var thread = history.Append(null, draft);
        history.Checkpoint(thread.Id, "draft", draft with
        {
            Answer = "answer", Pending = null, Reasoning = "first thought\nsecond thought"
        });

        var restored = Assert.Single(Assert.Single(History().List()).Turns);
        Assert.Equal("answer", restored.Answer);
        Assert.Null(restored.Pending);
        Assert.Equal("first thought\nsecond thought", restored.Reasoning);
    }

    /// <summary>Accept records written before reasoning support.</summary>
    [Fact]
    public void LegacyHistoryWithoutReasoningStillLoads()
    {
        var history = History();
        history.Append(null, new AssistantTurn("legacy prompt", "legacy answer", [], 0, Reasoning: "remove me"));
        string file = Assert.Single(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.True(json["Turns"]![0]!.AsObject().Remove("Reasoning"));
        File.WriteAllText(file, json.ToJsonString());

        var restored = Assert.Single(Assert.Single(History().List()).Turns);
        Assert.Equal("legacy prompt", restored.Prompt);
        Assert.Equal("legacy answer", restored.Answer);
        Assert.Null(restored.Reasoning);
    }

    /// <summary>Keep previous reasoning local during follow-up requests.</summary>
    [Fact]
    public async Task FollowUpRequestsOmitHistoricalReasoning()
    {
        var handler = new CaptureHandler();
        using var service = new Assistant(key => key switch
        {
            "OAK_AI_API_KEY" => "fixture",
            "OAK_AI_BASE_URL" => "https://example.invalid/v1",
            _ => "fixture"
        }, handler);
        var prior = new[]
        {
            new AssistantTurn("earlier question", "visible answer", [], 0,
                Reasoning: "reasoning must stay local")
        };

        Assert.Equal("current answer", await service.AskAsync("next question", false, false,
            _ => "", default, history: prior));
        Assert.DoesNotContain("reasoning must stay local", handler.Payload);
        var messages = JsonNode.Parse(handler.Payload)!["messages"]!.AsArray();
        Assert.Equal(3, messages.Count);
        Assert.Equal("visible answer", messages[1]!["content"]!.GetValue<string>());
        Assert.Equal("next question", messages[2]!["content"]!.GetValue<string>());
    }
}
