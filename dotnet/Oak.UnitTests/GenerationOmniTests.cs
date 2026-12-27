using System.Net;
using System.Text.Json.Nodes;
using Oak.Application;
using Xunit;

public sealed class GenerationOmniTests
{
    private sealed class Interaction : HttpMessageHandler
    {
        public int Calls;
        /// <summary>Capture requests sent to the Omni adapter.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal("https://example.invalid/v1beta/interactions", request.RequestUri!.AbsoluteUri);
            Assert.Equal("demo", request.Headers.GetValues("x-goog-api-key").Single());
            Assert.Null(request.Headers.Authorization);
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            Assert.Equal("5s", (string?)body["response_format"]!["duration"]);
            Assert.Equal("9:16", (string?)body["response_format"]!["aspect_ratio"]);
            Assert.Equal("image", (string?)body["input"]![1]!["type"]);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"status":"completed","steps":[
                      {"type":"user_input","content":[{"type":"video","data":"AQ=="}]},
                      {"type":"model_output","content":[{"type":"video","data":"Ag=="}]}]}
                    """)
            };
        }
    }

    /// <summary>Validate duration locally and extract only model output.</summary>
    [Fact]
    public async Task OmniUsesOnlyModelOutputAndRejectsInvalidDurationBeforeSending()
    {
        var handler = new Interaction();
        using var http = new HttpClient(handler);
        var client = new GenerationClient(http);
        var profile = new GenerationProfile("gemini", "https://example.invalid/v1beta", "gemini-omni-1.2-flash", "demo");
        var request = new GenerationRequest(true, "test", 720, 1280, 5, [1, 2, 3]);
        Assert.Equal(new byte[] { 2 }, await client.GenerateAsync(profile, request, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.GenerateAsync(profile, request with { Seconds = 16 }, default));
        Assert.Equal(1, handler.Calls);
    }
}
