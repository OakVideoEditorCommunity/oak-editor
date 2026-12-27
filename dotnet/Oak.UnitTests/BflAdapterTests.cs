using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

public sealed class BflAdapterTests
{
    private sealed record Captured(HttpMethod Method, string Url, string? Key, string? Authorization,
        string? ContentType, byte[]? Body)
    {
        public string Text => Body == null ? "" : Encoding.UTF8.GetString(Body);
    }

    private sealed class FakeHandler(Func<Captured, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        /// <summary>Capture BFL submission and polling requests.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            byte[]? body = request.Content == null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            string? key = request.Headers.TryGetValues("x-key", out var values)
                ? string.Join(",", values) : null;
            var captured = new Captured(request.Method, request.RequestUri!.AbsoluteUri, key,
                request.Headers.Authorization?.ToString(), request.Content?.Headers.ContentType?.MediaType, body);
            Requests.Add(captured);
            return respond(captured);
        }
    }

    /// <summary>Return a simulated job response.</summary>
    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    /// <summary>Serve downloaded image bytes.</summary>
    private static HttpResponseMessage BytesResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
    };

    /// <summary>Check the default model and separate polling from anonymous downloads.</summary>
    [Fact]
    public async Task DefaultsToFlux2ProPollsTrustedBflHostAndDownloadsAnonymously()
    {
        byte[] reference = [1, 2, 3, 4];
        byte[] expected = [9, 8, 7, 6];
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://api.bfl.ai/v1/flux-2-pro" => JsonResponse(
                """{"polling_url":"https://api.us.bfl.ai/v1/get_result?id=job-123"}"""),
            "https://api.us.bfl.ai/v1/get_result?id=job-123" => JsonResponse(
                """{"status":"Ready","result":{"sample":"https://cdn.example/image.png?sig=fixture"}}"""),
            "https://cdn.example/image.png?sig=fixture" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("bfl", "", "", "bfl-secret");

        byte[] result = await new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(false, "paint a fox", 1024, 768, 0, reference), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        var submit = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, submit.Method);
        Assert.Equal("bfl-secret", submit.Key);
        Assert.Equal("application/json", submit.ContentType);
        var body = JsonNode.Parse(submit.Text)!.AsObject();
        Assert.Equal("paint a fox", body["prompt"]!.GetValue<string>());
        Assert.Equal(1024, body["width"]!.GetValue<int>());
        Assert.Equal(768, body["height"]!.GetValue<int>());
        Assert.Equal("png", body["output_format"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(reference), body["input_image"]!.GetValue<string>());
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("bfl-secret", handler.Requests[1].Key);
        Assert.Null(handler.Requests[2].Key);
        Assert.Null(handler.Requests[2].Authorization);
    }

    /// <summary>Allow polling under a configured service prefix.</summary>
    [Fact]
    public async Task AcceptsPollingWithinConfiguredApiRoot()
    {
        byte[] expected = [5, 6, 7];
        var handler = new FakeHandler(call => call.Url switch
        {
            "https://images.example/v1/flux-kontext-pro" => JsonResponse(
                """{"polling_url":"https://images.example/v1/get_result?id=job-456"}"""),
            "https://images.example/v1/get_result?id=job-456" => JsonResponse(
                """{"status":"Ready","result":{"sample":"https://cdn.example/result.png"}}"""),
            "https://cdn.example/result.png" => BytesResponse(expected),
            _ => throw new InvalidDataException("Unexpected request")
        });
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("bfl", "https://images.example/v1", "flux-kontext-pro", "bfl-secret");

        byte[] result = await new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(false, "a forest", 512, 512, 0, null), default);

        Assert.Equal(expected, result);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("bfl-secret", handler.Requests[0].Key);
        Assert.Equal("bfl-secret", handler.Requests[1].Key);
        Assert.Null(handler.Requests[2].Key);
        Assert.False(JsonNode.Parse(handler.Requests[0].Text)!.AsObject().ContainsKey("input_image"));
    }

    /// <summary>Prevent job URLs from redirecting authenticated calls outside the service.</summary>
    [Theory]
    [InlineData("https://api.bfl.ai/v1", "https://evil.example/v1/get_result?id=job")]
    [InlineData("https://api.bfl.ai/v1", "https://api.us.bfl.ai/v1/other?id=job")]
    [InlineData("https://api.bfl.ai/v1", "https://api.us.bfl.ai:444/v1/get_result?id=job")]
    [InlineData("https://api.bfl.ai/v1", "http://api.us.bfl.ai/v1/get_result?id=job")]
    [InlineData("https://images.example/v1", "https://api.us.bfl.ai/v1/get_result?id=job")]
    public async Task RejectsPollingOutsideTrustBoundary(string baseUrl, string pollingUrl)
    {
        var handler = new FakeHandler(_ => JsonResponse(
            new JsonObject { ["polling_url"] = pollingUrl }.ToJsonString()));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("bfl", baseUrl, "flux-2-pro", "bfl-secret");

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new GenerationClient(http).GenerateAsync(
            profile, new GenerationRequest(false, "private prompt", 512, 512, 0, null), default));

        Assert.Single(handler.Requests);
        Assert.Equal("bfl-secret", handler.Requests[0].Key);
        Assert.DoesNotContain("bfl-secret", error.Message);
        Assert.DoesNotContain("private prompt", error.Message);
    }

    /// <summary>Reject unsupported video work locally.</summary>
    [Fact]
    public async Task RejectsVideoWithoutSubmitting()
    {
        var handler = new FakeHandler(_ => throw new InvalidDataException("Unexpected request"));
        using var http = new HttpClient(handler);
        var profile = new GenerationProfile("bfl", "https://api.bfl.ai/v1", "flux-2-pro", "bfl-secret");

        await Assert.ThrowsAsync<ArgumentException>(() => new GenerationClient(http).GenerateAsync(profile,
            new GenerationRequest(true, "a moving fox", 512, 512, 5, null), default));

        Assert.Empty(handler.Requests);
    }
}
