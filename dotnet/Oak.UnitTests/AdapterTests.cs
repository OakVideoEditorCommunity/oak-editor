using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

public sealed class AdapterTests
{
    private sealed record Captured(HttpMethod Method, string Url, IReadOnlyDictionary<string, string> Headers,
        string? ContentType, byte[]? Body)
    {
        public string Text => Body == null ? "" : Encoding.UTF8.GetString(Body);

        /// <summary>Read a captured request header.</summary>
        public string? Header(string name) =>
            Headers.TryGetValue(name, out var value) ? value : null;
    }

    private sealed class FakeHandler(Func<Captured, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        /// <summary>Intercept generation requests for protocol assertions.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            byte[]? body = request.Content == null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
                headers[header.Key] = string.Join(",", header.Value);
            if (request.Content != null)
                foreach (var header in request.Content.Headers)
                    headers.TryAdd(header.Key, string.Join(",", header.Value));
            var captured = new Captured(request.Method, request.RequestUri!.AbsoluteUri, headers,
                request.Content?.Headers.ContentType?.MediaType, body);
            Requests.Add(captured);
            return respond(captured);
        }
    }

    /// <summary>Return a JSON service reply.</summary>
    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    /// <summary>Simulate a binary asset download.</summary>
    private static HttpResponseMessage BytesResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
    };

    /// <summary>Keep service credentials off the final download.</summary>
    [Fact]
    public async Task CustomSyncPostsExampleAndDownloadsResultAnonymously()
    {
        byte[] expected = [4, 5, 6];
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://api.example.com/images/generations" => JsonResponse(
                """{"data":[{"url":"https://cdn.example/result.png"}]}"""),
            "https://cdn.example/result.png" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("custom", "https://api.example.com", "image-model",
            "fixture-secret", GenerationAdapter.Example(false));

        byte[] result = await new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(false, "paint a fox", 640, 480, 0, null), default);

        Assert.Equal(expected, result);
        Assert.Equal(2, handler.Requests.Count);
        var submit = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, submit.Method);
        Assert.Equal("application/json", submit.ContentType);
        Assert.Equal("Bearer fixture-secret", submit.Header("Authorization"));
        var body = JsonNode.Parse(submit.Text)!.AsObject();
        Assert.Equal("image-model", body["model"]!.GetValue<string>());
        Assert.Equal("paint a fox", body["prompt"]!.GetValue<string>());
        Assert.Equal(640, body["width"]!.GetValue<int>());
        Assert.Equal(480, body["height"]!.GetValue<int>());
        Assert.DoesNotContain("fixture-secret", submit.Text);
        var download = handler.Requests[1];
        Assert.Equal(HttpMethod.Get, download.Method);
        Assert.Null(download.Header("Authorization"));
        Assert.Null(download.Body);
    }

    /// <summary>Follow an asynchronous job to its asset.</summary>
    [Fact]
    public async Task CustomPolledJobPollsAndDownloads()
    {
        byte[] expected = [7, 8];
        string template = """
            {
              "auth": "bearer",
              "path": "jobs",
              "body": {"prompt":"{{prompt}}","seconds":"{{seconds}}"},
              "poll": {
                "id": "id",
                "path": "jobs/{{id}}",
                "status": "status",
                "success": ["done"],
                "failure": ["failed"],
                "interval": 1
              },
              "result": "output.url",
              "format": "url"
            }
            """;
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://api.example.com/jobs" => JsonResponse("""{"id":"job-42"}"""),
            "https://api.example.com/jobs/job-42" => JsonResponse(
                """{"status":"done","output":{"url":"https://cdn.example/out.mp4"}}"""),
            "https://cdn.example/out.mp4" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("custom", "https://api.example.com", "", "fixture-secret", template);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(true, "animate", 512, 512, 5, null), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("Bearer fixture-secret", handler.Requests[1].Header("Authorization"));
        Assert.Equal(HttpMethod.Get, handler.Requests[2].Method);
        Assert.Null(handler.Requests[2].Header("Authorization"));
        var body = JsonNode.Parse(handler.Requests[0].Text)!.AsObject();
        Assert.Equal("animate", body["prompt"]!.GetValue<string>());
        Assert.Equal(5, body["seconds"]!.GetValue<int>());
    }

    /// <summary>Preserve JSON types and escaping with optional references.</summary>
    [Fact]
    public async Task CustomSubstitutesTypedJsonEscapesAndOmitsAbsentReference()
    {
        byte[] reference = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] expected = [3, 2, 1];
        string template = """
            {
              "auth": "none",
              "path": "render",
              "body": {
                "model": "{{model}}",
                "prompt": "{{prompt}}",
                "width": "{{width}}",
                "height": "{{height}}",
                "seconds": "{{seconds}}",
                "ratio": "{{ratio}}",
                "image": "{{reference}}"
              },
              "result": "output",
              "format": "base64"
            }
            """;
        var handler = new FakeHandler(_ => JsonResponse(
            new JsonObject { ["output"] = Convert.ToBase64String(expected) }.ToJsonString()));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("custom", "http://127.0.0.1:8080/root", "video-model",
            "fixture-secret", template);
        string prompt = "quote \" slash \\ newline\nbrace {{model}} 汉字";

        byte[] result = await new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(true, prompt, 1280, 720, 5, reference), default);

        Assert.Equal(expected, result);
        Assert.Single(handler.Requests);
        var submit = handler.Requests[0];
        Assert.Equal("http://127.0.0.1:8080/root/render", submit.Url);
        Assert.Null(submit.Header("Authorization"));
        Assert.DoesNotContain("fixture-secret", submit.Url);
        Assert.DoesNotContain("fixture-secret", submit.Text);
        var body = JsonNode.Parse(submit.Text)!.AsObject();
        Assert.Equal("video-model", body["model"]!.GetValue<string>());
        Assert.Equal(prompt, body["prompt"]!.GetValue<string>());
        Assert.Equal(1280, body["width"]!.GetValue<int>());
        Assert.Equal(720, body["height"]!.GetValue<int>());
        Assert.Equal(5, body["seconds"]!.GetValue<int>());
        Assert.Equal("16:9", body["ratio"]!.GetValue<string>());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(reference),
            body["image"]!.GetValue<string>());

        byte[] second = await new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(true, "no reference", 512, 512, 5, null), default);

        Assert.Equal(expected, second);
        var without = JsonNode.Parse(handler.Requests[1].Text)!.AsObject();
        Assert.False(without.ContainsKey("image"));
    }

    /// <summary>Scope custom authentication to the service.</summary>
    [Fact]
    public async Task CustomUsesConfiguredHeaderAndKeepsDownloadAnonymous()
    {
        byte[] expected = [1, 2, 3];
        string template = """
            {
              "auth": "X-API-Key",
              "prefix": "Key ",
              "headers": {"X-Extra": "yes"},
              "path": "generate",
              "body": {"prompt": "{{prompt}}"},
              "result": "url",
              "format": "url"
            }
            """;
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://api.example.com/any/root/generate" => JsonResponse(
                """{"url":"https://cdn.example/asset.png"}"""),
            "https://cdn.example/asset.png" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("custom", "https://api.example.com/any/root", "",
            "custom-secret", template);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(false, "test", 512, 512, 0, null), default);

        Assert.Equal(expected, result);
        Assert.Equal(2, handler.Requests.Count);
        var api = handler.Requests[0];
        Assert.Equal("Key custom-secret", api.Header("X-API-Key"));
        Assert.Equal("yes", api.Header("X-Extra"));
        Assert.Null(api.Header("Authorization"));
        Assert.DoesNotContain("custom-secret", api.Url);
        Assert.DoesNotContain("custom-secret", api.Text);
        var download = handler.Requests[1];
        Assert.Null(download.Header("Authorization"));
        Assert.Null(download.Header("X-API-Key"));
        Assert.Null(download.Header("X-Extra"));
        Assert.Null(download.Body);
    }

    /// <summary>Validate templates before any network traffic.</summary>
    [Fact]
    public async Task CustomRejectsInvalidTemplatesBeforeRequests()
    {
        (string Name, string Template)[] cases =
        [
            ("empty", ""),
            ("malformed", "{"),
            ("array", "[]"),
            ("unknown field", """{"path":"x","body":{},"result":"url","format":"url","extra":1}"""),
            ("embedded placeholder", """{"path":"x","body":{"prompt":"hi {{prompt}}"},"result":"url","format":"url"}"""),
            ("unknown placeholder", """{"path":"x","body":{"prompt":"{{secret}}"},"result":"url","format":"url"}"""),
            ("id outside poll", """{"path":"x","body":{"prompt":"{{id}}"},"result":"url","format":"url"}"""),
            ("duplicate reference", """{"path":"x","body":{"image":"{{reference}}","mask":"{{reference}}"},"result":"url","format":"url"}"""),
            ("path traversal", """{"path":"../x","body":{},"result":"url","format":"url"}"""),
            ("absolute path", """{"path":"https://evil.example/x","body":{},"result":"url","format":"url"}"""),
            ("bad format", """{"path":"x","body":{},"result":"url","format":"xml"}"""),
            ("missing result", """{"path":"x","body":{}}"""),
            ("bad result selector", """{"path":"x","body":{},"result":"data..url","format":"url"}"""),
            ("bad auth header", """{"auth":"X Bad","path":"x","body":{},"result":"url","format":"url"}"""),
            ("header placeholder", """{"auth":"X-Key","path":"x","headers":{"X-Test":"{{prompt}}"},"body":{},"result":"url","format":"url"}"""),
            ("null field", """{"auth":"bearer","path":"x","prefix":null,"body":{},"result":"url","format":"url"}"""),
            ("poll binary", """{"path":"x","body":{},"format":"binary","poll":{"id":"id","path":"jobs/{{id}}","status":"status","success":["done"]}}"""),
            ("poll interval", """{"path":"x","body":{},"result":"url","format":"url","poll":{"id":"id","path":"jobs/{{id}}","status":"status","success":["done"],"interval":0}}"""),
            ("poll path", """{"path":"x","body":{},"result":"url","format":"url","poll":{"id":"id","path":"jobs/status","status":"status","success":["done"]}}"""),
            ("poll states", """{"path":"x","body":{},"result":"url","format":"url","poll":{"id":"id","path":"jobs/{{id}}","status":"status","success":["done"],"failure":["done"]}}""")
        ];
        var profile = new GenerationProfile("custom", "https://api.example.com", "model", "fixture-secret");
        foreach (var (name, template) in cases)
        {
            var handler = new FakeHandler(_ => throw new InvalidDataException("Unexpected request"));
            using var http = new HttpClient(handler);
            Exception? error = null;
            try
            {
                await new GenerationClient(http).GenerateAsync(profile with { Workflow = template },
                    new GenerationRequest(false, "test", 512, 512, 0, null), default);
            }
            catch (Exception caught)
            {
                error = caught;
            }
            Assert.True(error != null, name);
            Assert.Empty(handler.Requests);
        }
    }

    /// <summary>Honor host and model overrides on presets.</summary>
    [Theory]
    [InlineData("runway", "gen4_image", false, false, "text_to_image", "tasks")]
    [InlineData("runway", "gen4.5", true, true, "image_to_video", "tasks")]
    [InlineData("runway", "gen4.5", true, false, "text_to_video", "tasks")]
    [InlineData("replicate", "black-forest-labs/flux-schnell", false, false, "models/black-forest-labs/flux-schnell/predictions", "predictions")]
    [InlineData("replicate", "kwaivgi/kling-v2.1-master", true, true, "models/kwaivgi/kling-v2.1-master/predictions", "predictions")]
    [InlineData("luma", "ray-2", true, false, "generations", "generations")]
    public async Task PresetsUseTheConfiguredHostAndModel(string provider, string model, bool video,
        bool reference, string submit, string poll)
    {
        const string root = "https://api.example.com/v1/";
        const string url = "https://cdn.example/output";
        var handler = new FakeHandler(call =>
        {
            if (call.Url == url)
            {
                Assert.Null(call.Header("Authorization"));
                Assert.Null(call.Header("X-Runway-Version"));
                return BytesResponse([9]);
            }
            Assert.Equal("Bearer token", call.Header("Authorization"));
            if (provider == "runway") Assert.Equal("2024-11-06", call.Header("X-Runway-Version"));
            if (call.Method == HttpMethod.Post)
            {
                Assert.Equal(root + submit, call.Url);
                var body = JsonNode.Parse(call.Text)!;
                if (provider != "replicate") Assert.Equal(model, (string?)body["model"]);
                if (provider == "replicate") body = body["input"]!;
                Assert.Equal("scene", (string?)body[provider == "runway" ? "promptText" : "prompt"]);
                if (reference) Assert.StartsWith("data:image/jpeg;base64,", (string?)body[provider == "runway" ? "promptImage" : "start_image"]);
                if (provider == "luma") Assert.Equal("5s", (string?)body["duration"]);
                else if (video) Assert.Equal(5, (int?)body["duration"]);
                return JsonResponse("""{"id":"xyz"}""");
            }
            Assert.Equal(root + poll + "/xyz", call.Url);
            return JsonResponse(provider == "luma" ? """{"state":"completed","assets":{"video":"https://cdn.example/output"}}""" :
                provider == "replicate" && video ? """{"status":"succeeded","output":"https://cdn.example/output"}""" :
                """{"status":"SUCCEEDED","output":["https://cdn.example/output"]}""");
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile(provider, root, model, "token");
        GenerationStore.Validate(video ? new(null, profile) : new(profile, null));
        var result = await new GenerationClient(http).GenerateAsync(profile,
            new(video, "scene", 1280, 720, 5, reference ? [255,216,255] : null), default);
        Assert.Equal(new byte[] { 9 }, result);
        Assert.Equal(3, handler.Requests.Count);
    }

    /// <summary>Constrain job identifiers and cancel pending polling.</summary>
    [Fact]
    public async Task RejectMaliciousJobIdAndStopOnCancellation()
    {
        var profile = new GenerationProfile("custom", "https://test.example/v1", "", "", GenerationAdapter.Example(true));
        using var stop = new CancellationTokenSource();
        var handler = new FakeHandler(call =>
        {
            if (call.Method == HttpMethod.Post) return JsonResponse("""{"id":"42"}""");
            stop.Cancel();
            return JsonResponse("""{"status":"running"}""");
        });
        using var http = new HttpClient(handler);
        GenerationRequest request = new(true, "scene", 1280, 720, 5, null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GenerationClient(http).GenerateAsync(profile, request, stop.Token));
        Assert.Equal(2, handler.Requests.Count);
        var malicious = new FakeHandler(_ => JsonResponse("""{"id":"../secret"}"""));
        using var other = new HttpClient(malicious);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GenerationClient(other).GenerateAsync(profile, request, default));
        Assert.Single(malicious.Requests);
    }

    /// <summary>Poll the submitted ID without retrying terminal failures.</summary>
    [Fact]
    public async Task CustomPostPollingUsesTheSubmittedJobIdentifierAndStopsAtFailure()
    {
        var spec = JsonNode.Parse(GenerationAdapter.Example(true))!;
        spec["poll"]!["path"] = "status";
        spec["poll"]!["body"] = new JsonObject { ["task"] = "{{id}}" };
        var profile = new GenerationProfile("custom", "https://test.example/v1", "", "", spec.ToJsonString());
        var handler = new FakeHandler(call => call.Url.EndsWith("/videos", StringComparison.Ordinal)
            ? JsonResponse("""{"id":"job-1"}""") : JsonResponse("""{"status":"failed"}"""));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GenerationClient(http).GenerateAsync(profile, new(true, "scene", 1280, 720, 5, null), default));
        Assert.Equal(2, handler.Requests.Count);
        var last = handler.Requests[1];
        Assert.Equal(HttpMethod.Post, last.Method);
        Assert.Equal("job-1", (string?)JsonNode.Parse(last.Text)!["task"]);
    }

    /// <summary>Accept direct binary output from local adapters.</summary>
    [Fact]
    public async Task CustomLocalBinaryRequiresNoResultUrl()
    {
        var profile = new GenerationProfile("custom", "http://localhost:4040", "", "",
            """{"path":"draw","body":{"input":"{{base64}}"},"auth":"none","format":"binary"}""");
        var handler = new FakeHandler(_ => BytesResponse([2,4]));
        using var http = new HttpClient(handler);
        var result = await new GenerationClient(http).GenerateAsync(profile, new(false, "scene", 128, 128, 0, [1]), default);
        Assert.Equal(new byte[] { 2, 4 }, result);
        Assert.Equal("AQ==", (string?)JsonNode.Parse(Assert.Single(handler.Requests).Text)!["input"]);
    }
}
