using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

namespace Oak.UnitTests;

public sealed class AssistantStreamTests
{
    private sealed class SseHandler(Func<int, JsonObject, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<JsonObject> Requests { get; } = [];

        /// <summary>Return a controlled event stream.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer local-fixture", request.Headers.Authorization!.ToString());
            Assert.Equal("https://example.invalid/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            Assert.Equal("fixture", body["model"]!.GetValue<string>());
            Requests.Add(body);
            return respond(Requests.Count - 1, body);
        }
    }

    private sealed class ChunkedStream : Stream
    {
        private readonly Queue<byte[]> chunks = new();
        private readonly SemaphoreSlim available = new(0);
        private byte[]? current;
        private int offset;
        private bool completed;

        /// <summary>Feed a text fragment to the reader.</summary>
        public void Push(string text) => Push(Encoding.UTF8.GetBytes(text));

        /// <summary>Queue raw bytes including partial UTF-8 sequences.</summary>
        public void Push(byte[] bytes)
        {
            lock (chunks)
            {
                chunks.Enqueue(bytes);
                available.Release();
            }
        }

        /// <summary>Signal the end of the simulated stream.</summary>
        public void Complete()
        {
            lock (chunks)
            {
                if (completed) return;
                completed = true;
                available.Release();
            }
        }

        /// <summary>Wait for pending bytes or cancellation.</summary>
        private async ValueTask<bool> WaitForDataAsync(CancellationToken cancellationToken)
        {
            while (current == null || offset >= current.Length)
            {
                await available.WaitAsync(cancellationToken).ConfigureAwait(false);
                lock (chunks)
                {
                    if (chunks.Count > 0)
                    {
                        current = chunks.Dequeue();
                        offset = 0;
                    }
                    else if (completed)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>Serve the array-based asynchronous read contract.</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            if (!await WaitForDataAsync(cancellationToken).ConfigureAwait(false)) return 0;
            int count = Math.Min(buffer.Length, current!.Length - offset);
            current.AsMemory(offset, count).CopyTo(buffer);
            offset += count;
            return count;
        }

        /// <summary>Deliver the next available bytes to the streaming parser.</summary>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        /// <summary>Handle synchronous reads on the test stream.</summary>
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>Implement the read-only stream flush contract.</summary>
        public override void Flush() { }
        /// <summary>Prevent seeking in a live response.</summary>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>Disallow resizing a provider response.</summary>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>Reject writes through the consumer interface.</summary>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Create the assistant with a scripted stream.</summary>
    private static Assistant Open(HttpMessageHandler handler) => new(key => key switch
    {
        "OAK_AI_API_KEY" => " local-fixture ",
        "OAK_AI_BASE_URL" => "https://example.invalid/v1/",
        _ => "fixture"
    }, handler);

    /// <summary>Wrap fixture events as a streaming response.</summary>
    private static HttpResponseMessage SseResponse(ChunkedStream stream)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream")
        {
            CharSet = "utf-8"
        };
        return response;
    }

    /// <summary>Expose a controlled stream as server-sent events.</summary>
    private static HttpResponseMessage SseResponse(string wire)
    {
        var stream = new ChunkedStream();
        stream.Push(wire);
        stream.Complete();
        return SseResponse(stream);
    }

    /// <summary>Construct a rate-limit response with retry guidance.</summary>
    private static HttpResponseMessage TooManyRequests(TimeSpan? retryAfter = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter != null) response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter.Value);
        return response;
    }

    private const string Done = "data: [DONE]\n\n";

    /// <summary>Build a content delta for the streaming parser.</summary>
    private static string DeltaContent(string content) =>
        "data: {\"choices\":[{\"delta\":{\"content\":\"" + content + "\"}}]}\n\n";

    /// <summary>Frame a delta as a server-sent event.</summary>
    private static string DeltaEvent(JsonObject delta, string? finishReason = null)
    {
        var choice = new JsonObject { ["delta"] = delta };
        if (finishReason != null) choice["finish_reason"] = finishReason;
        var payload = new JsonObject { ["choices"] = new JsonArray(choice) };
        return "data: " + payload.ToJsonString() + "\n\n";
    }

    /// <summary>Split multibyte characters across transport reads.</summary>
    [Fact]
    public async Task StreamsChineseDeltasIncrementallyAcrossUtf8Chunks()
    {
        var stream = new ChunkedStream();
        var handler = new SseHandler((_, body) =>
        {
            Assert.True(body["stream"]?.GetValue<bool>());
            return SseResponse(stream);
        });
        using var client = Open(handler);
        var firstSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chunks = new List<string>();
        var ask = client.AskAsync("打个招呼", false, false, _ => throw new InvalidOperationException(), default,
            delta: chunk =>
            {
                chunks.Add(chunk);
                firstSeen.TrySetResult(true);
            });

        stream.Push(DeltaContent("你"));
        await firstSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["你"], chunks);

        byte[] second = Encoding.UTF8.GetBytes(DeltaContent("好，世界"));
        int split = Array.IndexOf(second, (byte)0xE5) + 1;
        stream.Push(second[..split]);
        stream.Push(second[split..]);
        stream.Push(Done);
        stream.Complete();

        Assert.Equal("你好，世界", await ask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["你", "好，世界"], chunks);
        Assert.Single(handler.Requests);
    }

    /// <summary>Reassemble streamed tool arguments before resuming generation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamsFragmentedToolCallsAndStreamsTheFinalAnswer(bool repeatHeaders)
    {
        var handler = new SseHandler((round, body) =>
        {
            Assert.True(body["stream"]?.GetValue<bool>());
            var stream = new ChunkedStream();
            if (round == 0)
            {
                stream.Push(DeltaEvent(new JsonObject
                {
                    ["role"] = "assistant",
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["index"] = repeatHeaders ? null : (int?)0,
                        ["id"] = "call_1",
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = "project_get_overview",
                            ["arguments"] = "{"
                        }
                    })
                }));
                stream.Push(DeltaEvent(new JsonObject
                {
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["index"] = repeatHeaders ? null : (int?)0,
                        ["id"] = repeatHeaders ? "call_1" : null,
                        ["type"] = repeatHeaders ? "function" : null,
                        ["function"] = new JsonObject
                        {
                            ["name"] = repeatHeaders ? "project_get_overview" : null,
                            ["arguments"] = "}"
                        }
                    })
                }));
                stream.Push(DeltaEvent(new JsonObject(), "tool_calls"));
                stream.Push(Done);
            }
            else if (round == 1)
            {
                stream.Push(DeltaContent("项目"));
                stream.Push(DeltaContent("就绪"));
                stream.Push(Done);
            }
            else
            {
                throw new InvalidOperationException("Unexpected request");
            }
            stream.Complete();
            return SseResponse(stream);
        });
        using var client = Open(handler);
        const string snapshot = """{"ok":true}""";
        string? requested = null;
        var deltas = new List<string>();
        var answer = await client.AskAsync("总结", true, false,
            name => { requested = name; return snapshot; }, default, delta: deltas.Add);

        Assert.Equal("项目就绪", answer);
        Assert.Equal(Assistant.Overview, requested);
        Assert.Equal(["项目", "就绪"], deltas);
        Assert.Equal(2, handler.Requests.Count);
        Assert.True(handler.Requests[0]["stream"]!.GetValue<bool>());
        Assert.True(handler.Requests[1]["stream"]!.GetValue<bool>());

        var messages = handler.Requests[1]["messages"]!.AsArray();
        var call = Assert.Single(messages[1]!["tool_calls"]!.AsArray())!;
        Assert.Equal("call_1", call["id"]!.GetValue<string>());
        Assert.Equal("function", call["type"]!.GetValue<string>());
        Assert.Equal("project_get_overview", call["function"]!["name"]!.GetValue<string>());
        Assert.Equal("{}", call["function"]!["arguments"]!.GetValue<string>());
        Assert.Equal(snapshot, messages[2]!["content"]!.GetValue<string>());
    }

    /// <summary>Interrupt a pending stream read on cancellation.</summary>
    [Fact]
    public async Task CancellingWhileStreamingStopsAndThrows()
    {
        using var cancel = new CancellationTokenSource();
        var stream = new ChunkedStream();
        var handler = new SseHandler((_, body) =>
        {
            Assert.True(body["stream"]?.GetValue<bool>());
            return SseResponse(stream);
        });
        using var client = Open(handler);
        var chunks = new List<string>();
        var ask = client.AskAsync("你好", false, false, _ => "", cancel.Token,
            delta: chunk =>
            {
                chunks.Add(chunk);
                cancel.Cancel();
            });

        stream.Push(DeltaContent("一"));
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            stream.Complete();
        }

        Assert.Equal(["一"], chunks);
        Assert.Single(handler.Requests);
    }

    /// <summary>Apply limits per event instead of to the entire conversation.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamsMoreThanOneMiBOfManySmallEvents(bool chunked)
    {
        const int count = 24000;
        var wire = new StringBuilder();
        var expected = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            wire.Append(DeltaContent("abcdefgh"));
            expected.Append("abcdefgh");
        }
        wire.Append(Done);
        byte[] bytes = Encoding.UTF8.GetBytes(wire.ToString());
        Assert.True(bytes.Length > 1024 * 1024);

        var handler = new SseHandler((_, body) =>
        {
            Assert.True(body["stream"]?.GetValue<bool>());
            if (chunked)
            {
                var stream = new ChunkedStream();
                stream.Push(bytes);
                stream.Complete();
                return SseResponse(stream);
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream")
            {
                CharSet = "utf-8"
            };
            response.Content.Headers.ContentLength = bytes.Length;
            return response;
        });
        using var client = Open(handler);
        var deltas = new List<string>();
        var answer = await client.AskAsync("大量事件", false, false, _ => "", default, delta: deltas.Add);

        Assert.Equal(expected.ToString(), answer);
        Assert.Equal(expected.ToString(), string.Concat(deltas));
    }

    /// <summary>Preserve paragraph boundaries across tool rounds.</summary>
    [Fact]
    public async Task SeparatesTextFromToolRoundAndFinalAnswerWithTwoNewlines()
    {
        var handler = new SseHandler((round, body) =>
        {
            Assert.True(body["stream"]?.GetValue<bool>());
            var stream = new ChunkedStream();
            if (round == 0)
            {
                stream.Push(DeltaContent("查看"));
                stream.Push(DeltaContent("中"));
                stream.Push(DeltaEvent(new JsonObject
                {
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["index"] = 0,
                        ["id"] = "call_1",
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = "project_get_overview",
                            ["arguments"] = "{}"
                        }
                    })
                }, "tool_calls"));
                stream.Push(Done);
            }
            else if (round == 1)
            {
                stream.Push(DeltaContent("最终"));
                stream.Push(DeltaContent("答复"));
                stream.Push(Done);
            }
            else
            {
                throw new InvalidOperationException("Unexpected request");
            }
            stream.Complete();
            return SseResponse(stream);
        });
        using var client = Open(handler);
        var deltas = new List<string>();
        var answer = await client.AskAsync("总结", true, false,
            _ => """{"ok":true}""", default, delta: deltas.Add);

        Assert.Equal("查看中\n\n最终答复", answer);
        Assert.Equal("查看中\n\n最终答复", string.Concat(deltas));
        Assert.Equal(2, handler.Requests.Count);
    }

    /// <summary>Accept provider bookkeeping without visible text.</summary>
    [Fact]
    public async Task AcceptsMiMoUsageOnlyAndEmptyDeltaChunks()
    {
        var wire = DeltaContent("好") +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":1}}\n\n" +
            "data: {\"usage\":{\"total_tokens\":4}}\n\n" +
            "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: {\"choices\":[{\"finish_reason\":\"stop\"}]}\n\n" +
            Done;
        using var client = Open(new SseHandler((_, _) => SseResponse(wire)));
        var chunks = new List<string>();
        var answer = await client.AskAsync("test", false, false, _ => "", default, delta: chunks.Add);
        Assert.Equal("好", answer);
        Assert.Equal(["好"], chunks);
    }

    /// <summary>Honor admissible retry delays before output starts.</summary>
    [Fact]
    public async Task Retries429BeforeStreamStartsWhenRetryAfterAllows()
    {
        var handler = new SseHandler((round, _) => round == 0
            ? TooManyRequests(TimeSpan.Zero)
            : SseResponse(DeltaContent("好") + Done));
        using var client = Open(handler);
        Assert.Equal("好", await client.AskAsync("test", false, false, _ => "", default));
        Assert.Equal(2, handler.Requests.Count);
    }

    /// <summary>Bound repeated rate-limit responses.</summary>
    [Fact]
    public async Task GivesUpAfterLimited429Retries()
    {
        var handler = new SseHandler((_, _) => TooManyRequests(TimeSpan.Zero));
        using var client = Open(handler);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.AskAsync("test", false, false, _ => "", default));
        Assert.Equal("HTTP 429", error.Message);
        Assert.Equal(3, handler.Requests.Count);
    }

    /// <summary>Do not start a new request after cancellation during backoff.</summary>
    [Fact]
    public async Task Cancels429BackoffWithoutRetrying()
    {
        using var cancel = new CancellationTokenSource();
        var handler = new SseHandler((_, _) =>
        {
            cancel.Cancel();
            return TooManyRequests(TimeSpan.FromSeconds(60));
        });
        using var client = Open(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.AskAsync("test", false, false, _ => "", cancel.Token));
        Assert.Single(handler.Requests);
    }

    /// <summary>Avoid duplicating tool side effects on retry.</summary>
    [Fact]
    public async Task Retrying429DoesNotReplayTools()
    {
        var handler = new SseHandler((round, _) => round switch
        {
            0 => SseResponse(DeltaEvent(new JsonObject
            {
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["index"] = 0,
                    ["id"] = "call_1",
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = "project_get_overview",
                        ["arguments"] = "{}"
                    }
                })
            }, "tool_calls") + Done),
            1 => TooManyRequests(TimeSpan.Zero),
            _ => SseResponse(DeltaContent("完成") + Done)
        });
        using var client = Open(handler);
        int calls = 0;
        string answer = await client.AskAsync("总结", true, false,
            _ => { calls++; return """{"ok":true}"""; }, default);
        Assert.Equal("完成", answer);
        Assert.Equal(1, calls);
        Assert.Equal(3, handler.Requests.Count);
    }

    /// <summary>Distinguish malformed JSON from normal completion.</summary>
    [Theory]
    [InlineData("data: not-json\n\n")]
    [InlineData("data: {\"choices\":[{\"delta\":\n\n")]
    [InlineData("data: {\"choices\":[]}\n\ndata: [DONE]\n\n")]
    [InlineData("data: {\"choices\":[{\"delta\":\"bad\"}]}\n\ndata: [DONE]\n\n")]
    [InlineData("data: {\"choices\":[{\"finish_reason\":null}]}\n\ndata: [DONE]\n\n")]
    [InlineData("data: {\"usage\":1}\n\ndata: [DONE]\n\n")]
    public async Task MalformedStreamEventsThrowJsonException(string wire)
    {
        using var client = Open(new SseHandler((_, _) => SseResponse(wire)));
        var chunks = new List<string>();
        await Assert.ThrowsAnyAsync<JsonException>(() =>
            client.AskAsync("test", false, false, _ => "", default, delta: chunks.Add));
        Assert.Empty(chunks);
    }

    /// <summary>Require a terminal event before accepting a response.</summary>
    [Theory]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"半\"}}]}\n\n")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"半\"}}]}")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"半\"}}]}\n\ndata: [DO")]
    public async Task TruncatedStreamFails(string wire)
    {
        using var client = Open(new SseHandler((_, _) => SseResponse(wire)));
        var chunks = new List<string>();
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.AskAsync("test", false, false, _ => "", default, delta: chunks.Add));
        Assert.True(error is JsonException or InvalidDataException,
            $"Expected a malformed-stream failure, got {error.GetType().Name}");
    }

    /// <summary>Exercise both protocols with a short deadline and a longer active stream.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReasoningKeepsTheRoundAlive(bool responses)
    {
        var stream = new ChunkedStream();
        using var client = new Assistant(key => key switch
        {
            "OAK_AI_API_KEY" => "fixture",
            "OAK_AI_BASE_URL" => "https://example.invalid/v1" + (responses ? "/responses" : ""),
            _ => "fixture"
        }, new IdleHandler(stream)) { IdleTimeout = TimeSpan.FromSeconds(5) };
        int parts = 0;
        client.ReasoningReceived += _ => parts++;
        var result = client.AskAsync("test", false, false, _ => "", default);
        // Span more than one idle window while allowing for delayed continuations
        // on loaded Windows runners. A fixed request deadline would still fail.
        const int chunks = 12;
        for (int i = 0; i < chunks; i++)
        {
            await Task.Delay(500);
            stream.Push(responses
                ? "data: {\"type\":\"response.reasoning_summary_text.delta\",\"delta\":\"step\"}\n\n"
                : DeltaEvent(new JsonObject { ["reasoning_content"] = "step" }));
        }
        stream.Push(responses
            ? "data: {\"type\":\"response.completed\",\"response\":{\"output\":[{\"type\":\"message\",\"content\":[{\"text\":\"ok\"}]}]}}\n\n"
            : DeltaContent("ok") + Done);
        Assert.Equal("ok", await result.WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.Equal(chunks, parts);
    }

    /// <summary>Keepalive comments cannot hide a stalled generation.</summary>
    [Fact]
    public async Task SilentStreamTimesOutDespiteHeartbeats()
    {
        var stream = new ChunkedStream();
        using var client = new Assistant(_ => "https://example.invalid", new IdleHandler(stream))
            { IdleTimeout = TimeSpan.FromMilliseconds(400) };
        var result = client.AskAsync("test", false, false, _ => "", default);
        for (int i = 0; i < 12 && !result.IsCompleted; i++)
        {
            stream.Push(": keepalive\n\n");
            await Task.Delay(80);
        }
        Assert.True(result.IsCompleted);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => result);
        Assert.Equal("AI request timed out", error.Message);
    }

    private sealed class IdleHandler(ChunkedStream stream) : HttpMessageHandler
    {
        /// <summary>Return a controllable SSE stream for either API route.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(SseResponse(stream));
    }
}
