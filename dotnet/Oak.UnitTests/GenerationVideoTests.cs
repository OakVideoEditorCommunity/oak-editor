using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

public sealed class GenerationVideoTests
{
    private sealed record Captured(HttpMethod Method, string Url, string? Authorization, string? GoogleKey,
        string? DashScopeAsync, string? ContentType, byte[]? Body)
    {
        public string Text => Body == null ? "" : Encoding.UTF8.GetString(Body);
    }

    private sealed class FakeHandler(Func<Captured, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        /// <summary>Capture asynchronous video generation traffic.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            byte[]? body = request.Content == null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            string? google = request.Headers.TryGetValues("x-goog-api-key", out var googleValues)
                ? string.Join(",", googleValues) : null;
            string? async = request.Headers.TryGetValues("X-DashScope-Async", out var asyncValues)
                ? string.Join(",", asyncValues) : null;
            var captured = new Captured(request.Method, request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization?.ToString(), google, async,
                request.Content?.Headers.ContentType?.MediaType, body);
            lock (Requests) Requests.Add(captured);
            return respond(captured);
        }
    }

    /// <summary>Return submission and status metadata.</summary>
    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    /// <summary>Serve the final generated movie.</summary>
    private static HttpResponseMessage BytesResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
    };

    /// <summary>Create an image input for video generation.</summary>
    private static byte[] PngReference() =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x11, 0x22, 0x33, 0x44];

    /// <summary>Construct a provider-neutral video request.</summary>
    private static GenerationRequest VideoRequest(byte[]? reference = null, string prompt = "a moving landscape") =>
        new(true, prompt, 1280, 720, 5, reference);

    /// <summary>Exercise multipart submission through content retrieval.</summary>
    [Fact]
    public async Task OpenAiPostsMultipartPollsAndReadsContent()
    {
        byte[] expected = [1, 2, 3, 4];
        byte[] reference = PngReference();
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://api.openai.com/v1/videos" => JsonResponse("""{"id":"video_123"}"""),
            "https://api.openai.com/v1/videos/video_123" =>
                JsonResponse("""{"id":"video_123","status":"completed"}"""),
            "https://api.openai.com/v1/videos/video_123/content" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("openai", "https://api.openai.com/v1", "sora-2", "openai-key");

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, VideoRequest(reference), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, call => Assert.Equal("Bearer openai-key", call.Authorization));
        var submit = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, submit.Method);
        Assert.StartsWith("multipart/form-data", submit.ContentType);
        string raw = Encoding.Latin1.GetString(submit.Body!);
        Assert.Contains("sora-2", raw);
        Assert.Contains("a moving landscape", raw);
        Assert.Contains("1280x720", raw);
        Assert.Contains("input_reference", raw);
        Assert.Contains("reference.png", raw);
        Assert.Contains("image/png", raw);
        Assert.Contains(Encoding.Latin1.GetString(reference), raw);
        Assert.True(raw.Contains("name=seconds") || raw.Contains("name=\"seconds\""));
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal(HttpMethod.Get, handler.Requests[2].Method);
    }

    /// <summary>Separate Aliyun task authorization from asset retrieval.</summary>
    [Fact]
    public async Task AliyunUsesAsyncTasksAndDownloadsWithoutCredentials()
    {
        byte[] expected = [5, 6, 7, 8];
        byte[] reference = PngReference();
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://dashscope.example/api/v1/services/aigc/video-generation/video-synthesis" =>
                JsonResponse("""{"output":{"task_id":"task-123"}}"""),
            "https://dashscope.example/api/v1/tasks/task-123" => JsonResponse(
                """{"output":{"task_status":"SUCCEEDED","video_url":"https://cdn.example/aliyun.mp4"}}"""),
            "https://cdn.example/aliyun.mp4" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("aliyun", "https://dashscope.example/api/v1",
            "wan2.2-i2v-plus", "ali-key");

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, VideoRequest(reference), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        var submit = handler.Requests[0];
        Assert.Equal("enable", submit.DashScopeAsync);
        Assert.Equal("Bearer ali-key", submit.Authorization);
        var body = JsonNode.Parse(submit.Text)!.AsObject();
        Assert.Equal("wan2.2-i2v-plus", body["model"]!.GetValue<string>());
        Assert.Equal("a moving landscape", body["input"]!["prompt"]!.GetValue<string>());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(reference),
            body["input"]!["img_url"]!.GetValue<string>());
        Assert.Equal("720P", body["parameters"]!["resolution"]!.GetValue<string>());
        Assert.Equal(5, body["parameters"]!["duration"]!.GetValue<int>());
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("Bearer ali-key", handler.Requests[1].Authorization);
        Assert.Null(handler.Requests[2].Authorization);
        Assert.Null(handler.Requests[2].GoogleKey);
    }

    /// <summary>Check the SiliconFlow status request method.</summary>
    [Fact]
    public async Task SiliconFlowPostsStatusAndDownloadsResult()
    {
        byte[] expected = [9, 10, 11];
        byte[] reference = PngReference();
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://api.siliconflow.cn/v1/video/submit" => JsonResponse("""{"requestId":"request-123"}"""),
            "https://api.siliconflow.cn/v1/video/status" => JsonResponse(
                """{"status":"succeed","results":{"videos":[{"url":"https://videos.example/result.mp4"}]}}"""),
            "https://videos.example/result.mp4" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("siliconflow", "https://api.siliconflow.cn/v1",
            "Wan-AI/Wan2.1-I2V-14B-720P", "sf-key");

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, VideoRequest(reference), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        var submit = handler.Requests[0];
        Assert.Equal("Bearer sf-key", submit.Authorization);
        var body = JsonNode.Parse(submit.Text)!.AsObject();
        Assert.Equal("768p", body["resolution"]!.GetValue<string>());
        Assert.Equal("16:9", body["ratio"]!.GetValue<string>());
        Assert.Equal("first_frame", body["images"]![0]!["role"]!.GetValue<string>());
        Assert.Equal(5, body["duration"]!.GetValue<int>());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(reference), body["images"]![0]!["url"]!.GetValue<string>());
        var status = handler.Requests[1];
        Assert.Equal(HttpMethod.Post, status.Method);
        Assert.Equal("Bearer sf-key", status.Authorization);
        Assert.Equal("request-123", JsonNode.Parse(status.Text)!["requestId"]!.GetValue<string>());
        Assert.Null(handler.Requests[2].Authorization);
    }

    /// <summary>Authorize a Gemini asset on the service origin.</summary>
    [Fact]
    public async Task GeminiUsesLongRunningOperationAndAuthenticatesSameHostDownload()
    {
        byte[] expected = [12, 13, 14];
        byte[] reference = PngReference();
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://generativelanguage.googleapis.com/v1beta/models/veo-3.0-generate-001:predictLongRunning" =>
                JsonResponse("""{"name":"operations/op-123"}"""),
            "https://generativelanguage.googleapis.com/v1beta/operations/op-123" => JsonResponse(
                """{"name":"operations/op-123","done":true,"response":{"generateVideoResponse":{"generatedSamples":[{"video":{"uri":"https://generativelanguage.googleapis.com/v1beta/files/file-123:download?alt=media"}}]}}}"""),
            "https://generativelanguage.googleapis.com/v1beta/files/file-123:download?alt=media" =>
                BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("gemini", "https://generativelanguage.googleapis.com/v1beta",
            "veo-3.0-generate-001", "gem-key");

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, VideoRequest(reference), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, call => Assert.Equal("gem-key", call.GoogleKey));
        Assert.All(handler.Requests, call => Assert.Null(call.Authorization));
        var body = JsonNode.Parse(handler.Requests[0].Text)!.AsObject();
        var instance = body["instances"]![0]!.AsObject();
        Assert.Equal("a moving landscape", instance["prompt"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(reference), instance["image"]!["bytesBase64Encoded"]!.GetValue<string>());
        Assert.Equal("image/png", instance["image"]!["mimeType"]!.GetValue<string>());
        Assert.Equal("16:9", body["parameters"]!["aspectRatio"]!.GetValue<string>());
        Assert.Equal(5, body["parameters"]!["durationSeconds"]!.GetValue<int>());
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal(HttpMethod.Get, handler.Requests[2].Method);
    }

    /// <summary>Strip service credentials on cross-origin retrieval.</summary>
    [Fact]
    public async Task GeminiCrossOriginDownloadOmitsApiKey()
    {
        byte[] expected = [15, 16, 17];
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://generativelanguage.googleapis.com/v1beta/models/veo-3:predictLongRunning" =>
                JsonResponse("""{"name":"operations/op-456"}"""),
            "https://generativelanguage.googleapis.com/v1beta/operations/op-456" => JsonResponse(
                """{"done":true,"response":{"generatedSamples":[{"video":{"uri":"https://cdn.example/gemini.mp4"}}]}}"""),
            "https://cdn.example/gemini.mp4" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("gemini", "https://generativelanguage.googleapis.com/v1beta",
            "veo-3", "gem-key");

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, VideoRequest(), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("gem-key", handler.Requests[0].GoogleKey);
        Assert.Equal("gem-key", handler.Requests[1].GoogleKey);
        Assert.Null(handler.Requests[2].GoogleKey);
        Assert.Null(handler.Requests[2].Authorization);
    }

    /// <summary>Reject unsafe job identifiers before polling.</summary>
    [Theory]
    [InlineData("openai", "https://api.openai.com/v1", "sora-2", """{"id":"../secret"}""")]
    [InlineData("aliyun", "https://dashscope.example/api/v1", "wan", """{"output":{"task_id":"task/secret"}}""")]
    [InlineData("siliconflow", "https://api.siliconflow.cn/v1", "wan", """{"requestId":"https://cdn.example/steal"}""")]
    [InlineData("gemini", "https://generativelanguage.googleapis.com/v1beta", "veo-3", """{"name":"operations/../secret"}""")]
    public async Task UnsafeRemoteIdsFailBeforePolling(string provider, string baseUrl, string model, string response)
    {
        var handler = new FakeHandler(_ => JsonResponse(response));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile(provider, baseUrl, model, "fixture-secret");

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new GenerationClient(http).GenerateAsync(
            profile, VideoRequest(prompt: "private prompt"), default));

        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.DoesNotContain("fixture-secret", error.Message);
        Assert.DoesNotContain("private prompt", error.Message);
    }
}
