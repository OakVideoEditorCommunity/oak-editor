using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

public sealed class GenerationImagesTests
{
    private sealed record Captured(HttpMethod Method, string Url, string? Authorization, string? GoogleKey,
        string? ContentType, byte[]? Body)
    {
        public string Text => Body == null ? "" : Encoding.UTF8.GetString(Body);
    }

    private sealed class FakeHandler(Func<Captured, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        /// <summary>Inspect provider-specific image requests.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            byte[]? body = request.Content == null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            string? auth = request.Headers.Authorization?.ToString();
            if (auth == null && request.Headers.TryGetValues("Authorization", out var values))
                auth = string.Join(",", values);
            string? google = request.Headers.TryGetValues("x-goog-api-key", out var googleValues)
                ? string.Join(",", googleValues) : null;
            var captured = new Captured(request.Method, request.RequestUri!.AbsoluteUri, auth, google,
                request.Content?.Headers.ContentType?.MediaType, body);
            lock (Requests) Requests.Add(captured);
            return respond(captured);
        }
    }

    /// <summary>Return generation metadata.</summary>
    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    /// <summary>Simulate image bytes from a result URL.</summary>
    private static HttpResponseMessage BytesResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
    };

    /// <summary>Build a PNG input for reference edits.</summary>
    private static byte[] PngReference() =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x11, 0x22, 0x33, 0x44];

    /// <summary>Encode a reference for inline transport.</summary>
    private static string DataUrl(byte[] bytes, string mime = "image/png") =>
        $"data:{mime};base64,{Convert.ToBase64String(bytes)}";

    /// <summary>Decode inline OpenAI results from JSON.</summary>
    [Fact]
    public async Task OpenAiGenerationPostsJsonAndDecodesBase64()
    {
        byte[] expected = [1, 2, 3, 4];
        var handler = new FakeHandler(_ => JsonResponse(
            $$"""{"data":[{"b64_json":"{{Convert.ToBase64String(expected)}}"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("openai", "https://api.openai.com/v1", "gpt-image-1", "fixture-secret");
        var request = new GenerationRequest(false, "draw a cat", 1024, 768, 0, null);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://api.openai.com/v1/images/generations", call.Url);
        Assert.Equal("Bearer fixture-secret", call.Authorization);
        Assert.StartsWith("application/json", call.ContentType);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        Assert.Equal("gpt-image-1", body["model"]!.GetValue<string>());
        Assert.Equal("draw a cat", body["prompt"]!.GetValue<string>());
        Assert.Equal("1024x768", body["size"]!.GetValue<string>());
        Assert.Equal(1, body["n"]!.GetValue<int>());
    }

    /// <summary>Submit reference edits as multipart uploads.</summary>
    [Fact]
    public async Task OpenAiUsesMultipartEditsForReference()
    {
        byte[] reference = PngReference();
        byte[] expected = [9, 8, 7];
        var handler = new FakeHandler(_ => JsonResponse(
            $$"""{"data":[{"b64_json":"{{Convert.ToBase64String(expected)}}"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("openai", "https://api.openai.com/v1", "gpt-image-1", "fixture-secret");
        var request = new GenerationRequest(false, "edit this image", 512, 512, 0, reference);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://api.openai.com/v1/images/edits", call.Url);
        Assert.Equal("Bearer fixture-secret", call.Authorization);
        Assert.StartsWith("multipart/form-data", call.ContentType);
        string raw = Encoding.Latin1.GetString(call.Body!);
        Assert.Contains("edit this image", raw);
        Assert.Contains("gpt-image-1", raw);
        Assert.Contains("512x512", raw);
        Assert.Contains("reference.png", raw);
        Assert.Contains("image/png", raw);
        Assert.Contains(Encoding.Latin1.GetString(reference), raw);
        Assert.True(raw.Contains("name=model") || raw.Contains("name=\"model\""));
        Assert.True(raw.Contains("name=image") || raw.Contains("name=\"image\""));
    }

    /// <summary>Keep generation credentials off asset URLs.</summary>
    [Fact]
    public async Task OpenAiDownloadsReturnedUrlWithoutCredentials()
    {
        byte[] expected = [5, 6, 7, 8];
        var handler = new FakeHandler(call => call.Url == "https://cdn.example/result.png"
            ? BytesResponse(expected)
            : JsonResponse("""{"data":[{"url":"https://cdn.example/result.png"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("openai", "https://api.openai.com/v1", "gpt-image-1", "fixture-secret");
        var request = new GenerationRequest(false, "draw a cat", 1024, 1024, 0, null);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("Bearer fixture-secret", handler.Requests[0].Authorization);
        var download = handler.Requests[1];
        Assert.Equal(HttpMethod.Get, download.Method);
        Assert.Equal("https://cdn.example/result.png", download.Url);
        Assert.Null(download.Authorization);
    }

    /// <summary>Check inline input on the Aliyun generation route.</summary>
    [Fact]
    public async Task AliyunSendsReferenceDataUrlOnGenerations()
    {
        byte[] reference = PngReference();
        byte[] expected = [10, 11, 12];
        var handler = new FakeHandler(_ => JsonResponse(
            $$"""{"data":[{"b64_json":"{{Convert.ToBase64String(expected)}}"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("aliyun", "https://dashscope.example/v1", "qwen-image-edit", "ali-key");
        var request = new GenerationRequest(false, "change the background", 768, 1024, 0, reference);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://dashscope.example/v1/images/generations", call.Url);
        Assert.Equal("Bearer ali-key", call.Authorization);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        Assert.Equal("qwen-image-edit", body["model"]!.GetValue<string>());
        Assert.Equal("change the background", body["prompt"]!.GetValue<string>());
        Assert.Equal(DataUrl(reference), body["image"]!.GetValue<string>());
    }

    /// <summary>Check SiliconFlow input arrays and output retrieval.</summary>
    [Fact]
    public async Task SiliconFlowSendsImagesArrayAndDownloadsImagesResult()
    {
        byte[] reference = PngReference();
        byte[] expected = [13, 14, 15];
        var handler = new FakeHandler(call => call.Url == "https://images.example/out.png"
            ? BytesResponse(expected)
            : JsonResponse("""{"images":[{"url":"https://images.example/out.png"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("siliconflow", "https://api.siliconflow.cn/v1",
            "Qwen/Qwen-Image-Edit", "sf-key");
        var request = new GenerationRequest(false, "make it blue", 768, 512, 0, reference);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        Assert.Equal(2, handler.Requests.Count);
        var call = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://api.siliconflow.cn/v1/images/generations", call.Url);
        Assert.Equal("Bearer sf-key", call.Authorization);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        Assert.Equal("Qwen/Qwen-Image-Edit", body["model"]!.GetValue<string>());
        Assert.Equal("make it blue", body["prompt"]!.GetValue<string>());
        Assert.Equal("768x512", body["image_size"]!.GetValue<string>());
        var images = body["images"]!.AsArray();
        Assert.Single(images);
        Assert.Equal(DataUrl(reference), images[0]!["url"]!.GetValue<string>());
        var download = handler.Requests[1];
        Assert.Equal(HttpMethod.Get, download.Method);
        Assert.Equal("https://images.example/out.png", download.Url);
        Assert.Null(download.Authorization);
    }

    /// <summary>Select native Gemini content generation for prompts.</summary>
    [Theory]
    [InlineData(1024, 1024, "1:1")]
    [InlineData(1920, 1080, "16:9")]
    [InlineData(1080, 1920, "9:16")]
    [InlineData(1200, 800, "3:2")]
    [InlineData(1300, 1000, "4:3")]
    public async Task GeminiWithoutReferenceUsesNativeGenerateContent(int width, int height, string ratio)
    {
        byte[] expected = [16, 17, 18];
        string encoded = Convert.ToBase64String(expected);
        var handler = new FakeHandler(_ => JsonResponse(
            $$$"""{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"{{{encoded}}}"}}]}}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("gemini", "https://generativelanguage.googleapis.com/v1beta/openai",
            "gemini-2.5-flash-image", "gem-key");
        var request = new GenerationRequest(false, "a mountain", width, height, 0, null);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash-image:generateContent",
            call.Url);
        Assert.Null(call.Authorization);
        Assert.Equal("gem-key", call.GoogleKey);
        Assert.DoesNotContain("gem-key", call.Url);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        var part = Assert.Single(body["contents"]![0]!["parts"]!.AsArray());
        Assert.Equal("a mountain", part!["text"]!.GetValue<string>());
        Assert.Null(part!["inlineData"]);
        Assert.Equal(ratio, body["generationConfig"]!["imageConfig"]!["aspectRatio"]!.GetValue<string>());
        var modalities = body["generationConfig"]!["responseModalities"]!.AsArray();
        Assert.Contains("IMAGE", modalities.Select(value => value!.GetValue<string>()));
    }

    /// <summary>Pass image and prompt through the native content route.</summary>
    [Fact]
    public async Task GeminiReferenceUsesNativeGenerateContent()
    {
        byte[] reference = PngReference();
        byte[] expected = [19, 20, 21];
        string encoded = Convert.ToBase64String(expected);
        var handler = new FakeHandler(_ => JsonResponse(
            $$$"""{"candidates":[{"content":{"parts":[{"text":"done"},{"inlineData":{"mimeType":"image/png","data":"{{{encoded}}}"}}]}}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("gemini", "https://generativelanguage.googleapis.com/v1beta",
            "gemini-2.5-flash-image", "gem-key");
        var request = new GenerationRequest(false, "add a hat", 768, 1024, 0, reference);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash-image:generateContent",
            call.Url);
        Assert.Null(call.Authorization);
        Assert.Equal("gem-key", call.GoogleKey);
        Assert.DoesNotContain("gem-key", call.Url);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        var parts = body["contents"]![0]!["parts"]!.AsArray();
        Assert.Contains(parts, part => (string?)part!["text"] == "add a hat");
        var inline = parts.Select(part => part?["inlineData"]).OfType<JsonObject>().Single();
        Assert.Equal("image/png", inline["mimeType"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(reference), inline["data"]!.GetValue<string>());
        Assert.Equal("3:4", body["generationConfig"]!["imageConfig"]!["aspectRatio"]!.GetValue<string>());
        var modalities = body["generationConfig"]!["responseModalities"]!.AsArray();
        Assert.Contains("IMAGE", modalities.Select(value => value!.GetValue<string>()));
    }

    /// <summary>Extract image bytes from a native Imagen prediction.</summary>
    [Fact]
    public async Task GeminiImagenUsesNativePredictAndDecodesPrediction()
    {
        byte[] expected = [20, 21, 22];
        string encoded = Convert.ToBase64String(expected);
        var handler = new FakeHandler(_ => JsonResponse(
            $$"""{"predictions":[{"bytesBase64Encoded":"{{encoded}}","mimeType":"image/png"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("gemini", "https://generativelanguage.googleapis.com/v1beta/openai",
            "models/imagen-4.0-generate-001", "gem-key");
        var request = new GenerationRequest(false, "a mountain", 1024, 768, 0, null);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/imagen-4.0-generate-001:predict",
            call.Url);
        Assert.Null(call.Authorization);
        Assert.Equal("gem-key", call.GoogleKey);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        var instance = Assert.Single(body["instances"]!.AsArray());
        Assert.Equal("a mountain", instance!["prompt"]!.GetValue<string>());
        Assert.Equal(1, body["parameters"]!["sampleCount"]!.GetValue<int>());
        Assert.Equal("4:3", body["parameters"]!["aspectRatio"]!.GetValue<string>());
    }

    /// <summary>Reject unsupported reference edits explicitly.</summary>
    [Fact]
    public async Task GeminiImagenRejectsReferenceInsteadOfDroppingIt()
    {
        var handler = new FakeHandler(_ => throw new InvalidDataException("Unexpected request"));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("gemini", "https://generativelanguage.googleapis.com/v1beta",
            "imagen-4.0-generate-001", "gem-key");
        var request = new GenerationRequest(false, "add a hat", 1024, 1024, 0, PngReference());

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            new GenerationClient(http).GenerateAsync(profile, request, default));

        Assert.Empty(handler.Requests);
    }

    /// <summary>Keep secrets out of missing-data failures.</summary>
    [Fact]
    public async Task MissingImageDataFailsWithoutLeakingSecrets()
    {
        var handler = new FakeHandler(_ => JsonResponse("""{"data":[{}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("openai", "https://api.openai.com/v1", "gpt-image-1", "fixture-secret");
        var request = new GenerationRequest(false, "a private prompt", 1024, 1024, 0, null);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GenerationClient(http).GenerateAsync(profile, request, default));

        Assert.DoesNotContain("fixture-secret", error.Message);
        Assert.DoesNotContain("a private prompt", error.Message);
    }

    /// <summary>Sanitize invalid inline image failures.</summary>
    [Fact]
    public async Task MalformedBase64FailsWithoutLeakingSecrets()
    {
        var handler = new FakeHandler(_ => JsonResponse("""{"data":[{"b64_json":"not-base64!"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("openai", "https://api.openai.com/v1", "gpt-image-1", "fixture-secret");
        var request = new GenerationRequest(false, "a cat", 1024, 1024, 0, null);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GenerationClient(http).GenerateAsync(profile, request, default));

        Assert.DoesNotContain("fixture-secret", error.Message);
    }

    /// <summary>Constrain Qwen image size and read inline results.</summary>
    [Theory]
    [InlineData(3840, 2160)]
    [InlineData(1920, 1080)]
    [InlineData(320, 180)]
    public async Task AliyunQwenEditUsesApprovedDimensionsAndInlineResponse(int width, int height)
    {
        var handler = new FakeHandler(_ => JsonResponse("""{"data":[{"b64_json":"AQID"}]}"""));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("aliyun", "https://dashscope.example/compatible-mode/v1", "qwen-image-3.0", "fake");
        var request = new GenerationRequest(false, "background", width, height, 0, PngReference());
        var approved = GenerationClient.OutputSize(profile, request);
        Assert.InRange(approved.Width * approved.Height, 512 * 512, 2048 * 2048);
        Assert.InRange(Math.Abs((double)approved.Width / approved.Height - (double)width / height), 0, .01);
        Assert.Equal(approved, GenerationClient.OutputSize(profile, approved));
        Assert.Equal(request, GenerationClient.OutputSize(profile with { Provider = "openai" }, request));
        Assert.Equal(new byte[] { 1, 2, 3 }, await new GenerationClient(http).GenerateAsync(profile, request, default));
        var body = JsonNode.Parse(Assert.Single(handler.Requests).Text)!;
        Assert.Equal("b64_json", body["response_format"]!.GetValue<string>());
        Assert.Equal($"{approved.Width}x{approved.Height}", body["size"]!.GetValue<string>());
        Assert.Equal(DataUrl(PngReference()), body["image"]!.GetValue<string>());
    }

    /// <summary>Preserve image-first ordering for native Qwen edits.</summary>
    [Fact]
    public async Task AliyunQwenNativeImageEditPostsImageBeforeTextAndDownloadsResult()
    {
        byte[] reference = PngReference();
        byte[] expected = [22, 23, 24];
        const string response =
            """{"output":{"choices":[{"message":{"content":[{"image":"https://cdn.example/result.png"}]}}]}}""";
        var handler = new FakeHandler(call => call.Url == "https://cdn.example/result.png"
            ? BytesResponse(expected)
            : JsonResponse(response));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("aliyun", "https://dashscope.aliyuncs.com/compatible-mode/v1",
            "qwen-image-3.0", "ali-key");
        var request = new GenerationRequest(false, "replace the sky", 768, 1024, 0, reference);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        Assert.Equal(2, handler.Requests.Count);
        var call = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://dashscope.aliyuncs.com/api/v1/services/aigc/multimodal-generation/generation",
            call.Url);
        Assert.Equal("Bearer ali-key", call.Authorization);
        Assert.StartsWith("application/json", call.ContentType);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        Assert.Equal("qwen-image-3.0", body["model"]!.GetValue<string>());
        var message = body["input"]!["messages"]![0]!.AsObject();
        Assert.Equal("user", message["role"]!.GetValue<string>());
        var content = message["content"]!.AsArray();
        Assert.Equal(2, content.Count);
        Assert.Equal(DataUrl(reference), content[0]!["image"]!.GetValue<string>());
        Assert.Equal("replace the sky", content[1]!["text"]!.GetValue<string>());
        var parameters = body["parameters"]!.AsObject();
        Assert.Equal("768*1024", parameters["size"]!.GetValue<string>());
        Assert.Equal(1, parameters["n"]!.GetValue<int>());
        var download = handler.Requests[1];
        Assert.Equal(HttpMethod.Get, download.Method);
        Assert.Equal("https://cdn.example/result.png", download.Url);
        Assert.Null(download.Authorization);
    }

    /// <summary>Use a text-only request when no image is present.</summary>
    [Fact]
    public async Task AliyunQwenNativeTextOnlyPostsTextAndDownloadsResult()
    {
        byte[] expected = [25, 26, 27];
        const string response =
            """{"output":{"choices":[{"message":{"content":[{"image":"https://cdn.example/result.png"}]}}]}}""";
        var handler = new FakeHandler(call => call.Url == "https://cdn.example/result.png"
            ? BytesResponse(expected)
            : JsonResponse(response));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("aliyun", "https://dashscope.aliyuncs.com/compatible-mode/v1",
            "qwen-image-3.0", "ali-key");
        var request = new GenerationRequest(false, "a lighthouse", 1024, 768, 0, null);

        byte[] result = await new GenerationClient(http).GenerateAsync(profile, request, default);

        Assert.Equal(expected, result);
        Assert.Equal(2, handler.Requests.Count);
        var call = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://dashscope.aliyuncs.com/api/v1/services/aigc/multimodal-generation/generation",
            call.Url);
        Assert.Equal("Bearer ali-key", call.Authorization);
        Assert.StartsWith("application/json", call.ContentType);
        var body = JsonNode.Parse(call.Text)!.AsObject();
        Assert.Equal("qwen-image-3.0", body["model"]!.GetValue<string>());
        var message = body["input"]!["messages"]![0]!.AsObject();
        Assert.Equal("user", message["role"]!.GetValue<string>());
        var content = message["content"]!.AsArray();
        Assert.Single(content);
        Assert.Equal("a lighthouse", content[0]!["text"]!.GetValue<string>());
        var parameters = body["parameters"]!.AsObject();
        Assert.Equal("1024*768", parameters["size"]!.GetValue<string>());
        Assert.Equal(1, parameters["n"]!.GetValue<int>());
        var download = handler.Requests[1];
        Assert.Equal(HttpMethod.Get, download.Method);
        Assert.Equal("https://cdn.example/result.png", download.Url);
        Assert.Null(download.Authorization);
    }

    /// <summary>Exclude provider payloads from generation errors.</summary>
    [Fact]
    public void GenerationErrorsNeverEchoProviderPayloads()
    {
        var error = GenerationFailure.From(new HttpRequestException("secret-url", null, HttpStatusCode.Unauthorized));
        Assert.Equal(new AssistantFailure(AssistantFailureKind.Generation, "HTTP 401"), AssistantChat.Classify(error, false));
        Assert.Equal("timeout", GenerationFailure.From(new TaskCanceledException("secret")).Message);
        Assert.Equal("response", GenerationFailure.From(new InvalidDataException("secret")).Message);
        Assert.Equal("network", GenerationFailure.From(new HttpRequestException("secret")).Message);
    }
}
