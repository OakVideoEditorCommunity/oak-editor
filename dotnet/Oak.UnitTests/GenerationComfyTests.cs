using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

public sealed class GenerationComfyTests
{
    private sealed record Captured(HttpMethod Method, string Url, string? Authorization, string? ContentType,
        byte[]? Body)
    {
        public string Text => Body == null ? "" : Encoding.UTF8.GetString(Body);
    }

    private sealed class FakeHandler(Func<Captured, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        /// <summary>Capture workflow service requests.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            byte[]? body = request.Content == null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var captured = new Captured(request.Method, request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization?.ToString(), request.Content?.Headers.ContentType?.MediaType, body);
            Requests.Add(captured);
            return respond(captured);
        }
    }

    private sealed class WorkflowFixture : IDisposable
    {
        public string Path { get; }

        /// <summary>Create a temporary generation workflow.</summary>
        public WorkflowFixture(string json)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"oak-comfy-{Guid.NewGuid():N}.json");
            File.WriteAllText(Path, json);
        }

        /// <summary>Remove the fixture workflow.</summary>
        public void Dispose()
        {
            if (File.Exists(Path)) File.Delete(Path);
        }
    }

    /// <summary>Return job metadata from the simulated server.</summary>
    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    /// <summary>Serve the generated asset.</summary>
    private static HttpResponseMessage BytesResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
    };

    /// <summary>Configure a local workflow profile.</summary>
    private static GenerationProfile Profile(string workflow) =>
        new("comfyui", "http://127.0.0.1:8188", "", "fixture-secret", workflow);

    /// <summary>Check typed substitution and the reference upload lifecycle.</summary>
    [Fact]
    public async Task ComfySubstitutesJsonValuesUploadsReferenceAndDownloadsOutput()
    {
        using var workflow = new WorkflowFixture("""
            {
              "1": {
                "inputs": {
                  "text": "{{prompt}}",
                  "image": "{{image}}",
                  "width": {{width}},
                  "height": "{{height}}",
                  "seconds": {{seconds}},
                  "untouched": "prefix {{prompt}}"
                }
              }
            }
            """);
        byte[] reference = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] expected = [9, 8, 7, 6];
        string prompt = "keep {{image}} and {{width}} literal; \", ../../history/private";
        var handler = new FakeHandler(call => call.Url switch
        {
            "http://127.0.0.1:8188/upload/image" => JsonResponse(
                """{"name":"stored.png","subfolder":"inputs/nested","type":"input"}"""),
            "http://127.0.0.1:8188/prompt" => JsonResponse("""{"prompt_id":"job_123-abc"}"""),
            "http://127.0.0.1:8188/history/job_123-abc" => JsonResponse("""
                {"job_123-abc":{"outputs":{"1":{"images":[
                  {"filename":"result image.png","subfolder":"outputs/nested","type":"output"}
                ]}}}}
                """),
            "http://127.0.0.1:8188/view?filename=result%20image.png&subfolder=outputs%2Fnested&type=output" =>
                BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);

        byte[] result = await new GenerationClient(http).GenerateAsync(Profile(workflow.Path),
            new GenerationRequest(false, prompt, 640, 480, 0, reference), default);

        Assert.Equal(expected, result);
        Assert.Equal(4, handler.Requests.Count);
        Assert.All(handler.Requests, call => Assert.Equal("Bearer fixture-secret", call.Authorization));
        var upload = handler.Requests[0];
        Assert.StartsWith("multipart/form-data", upload.ContentType);
        string multipart = Encoding.Latin1.GetString(upload.Body!);
        Assert.Contains("oak-", multipart);
        Assert.Contains(".png", multipart);
        Assert.Contains(Encoding.Latin1.GetString(reference), multipart);
        Assert.Contains("input", multipart);
        var queued = JsonNode.Parse(handler.Requests[1].Text)!.AsObject();
        var inputs = queued["prompt"]!["1"]!["inputs"]!;
        Assert.Equal(prompt, inputs["text"]!.GetValue<string>());
        Assert.Equal("inputs/nested/stored.png", inputs["image"]!.GetValue<string>());
        Assert.Equal(640, inputs["width"]!.GetValue<int>());
        Assert.Equal(480, inputs["height"]!.GetValue<int>());
        Assert.Equal(0, inputs["seconds"]!.GetValue<int>());
        Assert.Equal("prefix {{prompt}}", inputs["untouched"]!.GetValue<string>());
        Assert.DoesNotContain("fixture-secret", queued.ToJsonString());
    }

    /// <summary>Poll video history through binary result delivery.</summary>
    [Fact]
    public async Task ComfyVideoPollsHistoryAndReturnsGifBytes()
    {
        using var workflow = new WorkflowFixture("""
            {"1":{"inputs":{"text":"{{prompt}}","width":{{width}},"height":{{height}},"seconds":{{seconds}}}}}
            """);
        byte[] expected = [4, 5, 6];
        int histories = 0;
        var handler = new FakeHandler(call =>
        {
            if (call.Url == "http://127.0.0.1:8188/prompt")
                return JsonResponse("""{"prompt_id":"video-job"}""");
            if (call.Url == "http://127.0.0.1:8188/history/video-job")
            {
                histories++;
                return JsonResponse(histories == 1
                    ? """{"video-job":{"status":{"status_str":"running","completed":false}}}"""
                    : """{"video-job":{"outputs":{"9":{"gifs":[{"filename":"motion.webm","subfolder":"","type":"output","format":"video/webm"}]}}}}""");
            }
            if (call.Url == "http://127.0.0.1:8188/view?filename=motion.webm&subfolder=&type=output")
                return BytesResponse(expected);
            throw new InvalidDataException("Unexpected request");
        });
        using var http = new HttpClient(handler);

        byte[] result = await new GenerationClient(http).GenerateAsync(Profile(workflow.Path),
            new GenerationRequest(true, "animate", 512, 512, 4, null), default);

        Assert.Equal(expected, result);
        Assert.Equal(2, histories);
        Assert.Equal(4, handler.Requests.Count);
        var body = JsonNode.Parse(handler.Requests[0].Text)!;
        Assert.Equal(4, body["prompt"]!["1"]!["inputs"]!["seconds"]!.GetValue<int>());
    }

    /// <summary>Validate server IDs before building polling paths.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("../other")]
    [InlineData("job?route=other")]
    [InlineData("job\n/private")]
    public async Task ComfyRejectsUnsafePromptIds(string id)
    {
        using var workflow = new WorkflowFixture("""{"1":{"inputs":{"text":"{{prompt}}"}}}""");
        var handler = new FakeHandler(_ => JsonResponse(new JsonObject { ["prompt_id"] = id }.ToJsonString()));
        using var http = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GenerationClient(http).GenerateAsync(Profile(workflow.Path),
                new GenerationRequest(false, "test", 512, 512, 0, null), default));

        Assert.DoesNotContain("fixture-secret", error.Message);
        Assert.Single(handler.Requests);
    }

    /// <summary>Constrain output paths before requesting bytes.</summary>
    [Theory]
    [InlineData("../secret.png", "")]
    [InlineData("result.png", "../secret")]
    [InlineData("result.png", "..\\secret")]
    public async Task ComfyRejectsUnsafeOutputPathsBeforeDownloading(string name, string subfolder)
    {
        using var workflow = new WorkflowFixture("""{"1":{"inputs":{"text":"{{prompt}}"}}}""");
        var file = new JsonObject
        {
            ["filename"] = name, ["subfolder"] = subfolder, ["type"] = "output"
        };
        var history = new JsonObject
        {
            ["job"] = new JsonObject
            {
                ["outputs"] = new JsonObject
                {
                    ["1"] = new JsonObject { ["images"] = new JsonArray(file) }
                }
            }
        };
        int calls = 0;
        var handler = new FakeHandler(_ => ++calls == 1
            ? JsonResponse("""{"prompt_id":"job"}""")
            : JsonResponse(history.ToJsonString()));
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GenerationClient(http).GenerateAsync(Profile(workflow.Path),
                new GenerationRequest(false, "test", 512, 512, 0, null), default));

        Assert.Equal(2, handler.Requests.Count);
        Assert.EndsWith("/history/job", handler.Requests[1].Url);
        Assert.DoesNotContain(handler.Requests, call => call.Url.Contains("/view?", StringComparison.Ordinal));
    }

    /// <summary>Require a referenced image before submitting a dependent workflow.</summary>
    [Fact]
    public async Task ComfyImagePlaceholderRequiresReferenceBeforeNetworkTraffic()
    {
        using var workflow = new WorkflowFixture("""{"1":{"inputs":{"image":"{{image}}"}}}""");
        var handler = new FakeHandler(_ => throw new InvalidDataException("Unexpected request"));
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GenerationClient(http).GenerateAsync(Profile(workflow.Path),
                new GenerationRequest(false, "test", 512, 512, 0, null), default));

        Assert.Empty(handler.Requests);
    }
}
