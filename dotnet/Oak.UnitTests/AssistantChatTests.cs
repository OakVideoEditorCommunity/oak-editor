using System.Net;
using System.Text.Json;
using Oak.Application;
using Xunit;

namespace Oak.UnitTests;

public class AssistantChatTests
{
    /// <summary>Allow queuing a nonempty draft during generation.</summary>
    [Fact]
    public void Send_guard_needs_key_and_draft_but_not_an_idle_run()
    {
        Assert.True(AssistantChat.CanSend(true, true));
        Assert.False(AssistantChat.CanSend(false, true));
        Assert.False(AssistantChat.CanSend(true, false));
    }

    /// <summary>Preserve multiline input and modal confirmation shortcuts.</summary>
    [Fact]
    public void Enter_sends_only_plain_enter_outside_a_confirm()
    {
        Assert.True(AssistantChat.EnterSends("enter", false, false));
        Assert.False(AssistantChat.EnterSends("enter", true, false));
        Assert.False(AssistantChat.EnterSends("escape", false, false));
        Assert.False(AssistantChat.EnterSends("enter", false, true));
    }

    /// <summary>Ignore stale callbacks without cancelling the current run.</summary>
    [Fact]
    public void Generation_guard_retires_only_superseded_runs()
    {
        Assert.False(AssistantChat.GenerationStale(3, 3));
        Assert.True(AssistantChat.GenerationStale(4, 3));
    }

    /// <summary>Keep errors visible even with queued work.</summary>
    [Fact]
    public void Strip_precedence_is_error_then_queue_then_busy()
    {
        string? error = AssistantChat.ComposeStatus("API failed", "HTTP 429", "Queued", true, "Thinking", "[1/4]");
        Assert.Equal("API failed — HTTP 429", error);
        Assert.Equal("Queued", AssistantChat.ComposeStatus(null, null, "Queued", true, "Thinking", "[1/4]"));
        Assert.Equal("Thinking — [2/4 50%]", AssistantChat.ComposeStatus(null, null, null, true, "Thinking", "[2/4 50%]"));
        Assert.Equal("Thinking", AssistantChat.ComposeStatus(null, null, null, true, "Thinking", null));
        Assert.Null(AssistantChat.ComposeStatus(null, null, null, false, "Thinking", null));
    }

    /// <summary>Distinguish explicit cancellation from transport and service failures.</summary>
    [Fact]
    public void Classify_distinguishes_stop_from_timeout_and_network_from_api()
    {
        Assert.Equal(AssistantFailureKind.Stopped, AssistantChat.Classify(new OperationCanceledException(), true).Kind);
        Assert.Equal(AssistantFailureKind.Timeout, AssistantChat.Classify(new OperationCanceledException(), false).Kind);
        Assert.Equal(AssistantFailureKind.Timeout, AssistantChat.Classify(new TimeoutException("slow"), false).Kind);
        Assert.Equal(AssistantFailureKind.Network, AssistantChat.Classify(new HttpRequestException("offline"), false).Kind);
        var api = AssistantChat.Classify(
            new HttpRequestException("HTTP 429", null, HttpStatusCode.TooManyRequests), false);
        Assert.Equal(AssistantFailureKind.Api, api.Kind);
        Assert.Contains("HTTP 429", api.Detail);
        Assert.Equal(AssistantFailureKind.Api,
            AssistantChat.Classify(new HttpRequestException("HTTP 503"), false).Kind);
    }

    /// <summary>Map protocol failures to actionable UI categories.</summary>
    [Fact]
    public void Classify_maps_tool_and_response_failures()
    {
        Assert.Equal(AssistantFailureKind.BadResponse, AssistantChat.Classify(new JsonException("bad"), false).Kind);
        Assert.Equal(AssistantFailureKind.ToolLimit,
            AssistantChat.Classify(new InvalidDataException("Tool limit reached"), false).Kind);
        Assert.Equal(AssistantFailureKind.TooLarge,
            AssistantChat.Classify(new InvalidDataException("Context too large"), false).Kind);
        Assert.Equal(AssistantFailureKind.TooLarge,
            AssistantChat.Classify(new ArgumentException("Prompt too long"), false).Kind);
        Assert.Equal(AssistantFailureKind.Config,
            AssistantChat.Classify(new ArgumentException("OAK_AI_BASE_URL"), false).Kind);
        Assert.Equal(AssistantFailureKind.Config,
            AssistantChat.Classify(new ArgumentException("Endpoint changed"), false).Kind);
        var config = AssistantChat.Classify(new InvalidOperationException("AI_NOT_CONFIGURED"), false);
        Assert.Equal(AssistantFailureKind.Config, config.Kind);
        Assert.Equal("", config.Detail);
        Assert.Equal(AssistantFailureKind.Unknown, AssistantChat.Classify(new Exception("boom"), false).Kind);
    }

    /// <summary>Bound provider details shown in the status strip.</summary>
    [Fact]
    public void Classify_caps_unbounded_error_detail()
    {
        var failure = AssistantChat.Classify(new Exception(new string('x', 1000)), false);
        Assert.Equal(AssistantFailureKind.Unknown, failure.Kind);
        Assert.Equal(300, failure.Detail.Length);
    }
}
