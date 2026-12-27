using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using Oak.Application;
using Xunit;

namespace Oak.UnitTests;

public sealed class ResponsesTests
{
    private const string Route = "https://example.invalid/v1/responses";

    private sealed class Handler(Func<HttpRequestMessage, string, string> reply) : HttpMessageHandler
    {
        /// <summary>Keep all token exchanges and inference requests off the network.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var payload = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancel);
            return new(HttpStatusCode.OK) { Content = new StringContent(reply(request, payload)) };
        }
    }

    /// <summary>Verify streamed text and replay of an Oak function through the real assistant loop.</summary>
    [Fact]
    public async Task CallsAndReplaysTools()
    {
        int round = 0;
        using var service = new Assistant(new AiSettings(Route, "fixture", "key", Route), new Handler((request, payload) =>
        {
            Assert.Equal("Bearer key", request.Headers.Authorization!.ToString());
            Assert.Equal(Route, request.RequestUri!.AbsoluteUri);
            var body = JsonNode.Parse(payload)!;
            Assert.False((bool)body["store"]!);
            Assert.True((bool)body["stream"]!);
            Assert.Contains(body["tools"]!.AsArray(), t => (string?)t!["name"] == "project_get_overview");
            if (++round == 1)
                return """
                    data: {"type":"response.completed","response":{"output":[{"type":"reasoning","encrypted_content":"fixture"},{"type":"function_call","name":"project_get_overview","arguments":"{}","call_id":"xyz"}]}}
                    """ + "\n\n";
            var input = body["input"]!.AsArray();
            Assert.Contains(input, item => (string?)item?["encrypted_content"] == "fixture");
            Assert.Equal("function_call", (string?)input[^2]!["type"]);
            Assert.Equal("function_call_output", (string?)input[^1]!["type"]);
            Assert.Equal("xyz", (string?)input[^1]!["call_id"]);
            return """
                data: {"type":"response.output_text.delta","delta":"Ready"}

                data: {"type":"response.completed","response":{"output":[{"type":"message","content":[{"type":"output_text","text":"Ready"}]}]}}
                """ + "\n\n";
        }));
        var text = new List<string>();
        Assert.Equal("Ready", await service.AskAsync("test", true, false, name =>
        {
            Assert.Equal(Assistant.Overview, name);
            return "{}";
        }, default, delta: text.Add));
        Assert.Equal(["Ready"], text);
        Assert.Equal(2, round);
        Assert.Equal("https://example.invalid/v1/models", service.ModelsEndpoint.AbsoluteUri);
    }

    [Fact]
    public async Task ResponsesImageNearBudgetUsesCompactWireEncoding()
    {
        var settings = new AiSettings(Route, "fixture", "key", Route) { RequestBudgetMiB = 1 };
        using var service = new Assistant(settings, new Handler((_, body) =>
        {
            Assert.Contains("++++", body);
            Assert.InRange(Encoding.UTF8.GetByteCount(body), 520000, 1024 * 1024);
            return """
                data: {"type":"response.completed","response":{"output":[{"type":"message","content":[{"text":"OK"}]}]}}
                """ + "\n\n";
        }));
        var bytes = Convert.FromBase64String(new string('+', 520000));
        Assert.Equal("OK", await service.AskAsync("检查图片", true, false, _ => "{}", default,
            frames: [new AssistantFrame("00:00", bytes)]));
    }

    /// <summary>Never run a tool based on an intermediate event followed by a disconnect.</summary>
    [Fact]
    public async Task TruncatedCallIsNotExecuted()
    {
        using var service = new Assistant(new AiSettings(Route, "fixture", "key", Route), new Handler((_, _) =>
            """
            data: {"type":"response.output_item.done","item":{"type":"function_call","name":"project_get_overview","arguments":"{}","call_id":"xyz"}}

            data: [DONE]
            """ + "\n\n"));
        await Assert.ThrowsAsync<JsonException>(() => service.AskAsync("test", true, false, _ => "{}", default, toolStatus: (_, _) => throw new Exception()));
    }

    [Fact]
    public void PlanCatalogUsesVisibleSlugsAndLabels()
    {
        using var service = new Assistant(new AiSettings(Route, "demo") { UseChatGpt = true });
        var models = service.ParseModels(JsonNode.Parse("""
            {"models":[{"slug":"a","visibility":"list","display_name":"Shown"},{"slug":"b","visibility":"hide"}]}
            """), default);
        Assert.Equal(["a"], models);
        Assert.Equal("Shown", service.ModelLabels["a"]);
    }

    /// <summary>Plan requests use namespaced tools, developer instructions and inline images.</summary>
    [Fact]
    public void PlanPayload()
    {
        var request = Assistant.ResponsesPayload(JsonNode.Parse("""
            {"model":"demo","messages":[{"role":"system","content":"rules"},{"role":"user","content":[{"type":"image_url","image_url":{"url":"data:image/png;base64,YQ=="}}]}],"tools":[{"function":{"name":"preview_frame"}}]}
            """)!.AsObject(), true);
        Assert.Equal("namespace", (string?)request["tools"]![0]!["type"]);
        Assert.Equal("developer", (string?)request["input"]![0]!["role"]);
        Assert.Equal("input_image", (string?)request["input"]![1]!["content"]![0]!["type"]);
    }

    /// <summary>Neither saved nor environment keys can redirect a plan request.</summary>
    [Fact]
    public void PlanIsPinned()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "ai.json");
            AiSettingsStore.Save(path, new AiSettings(Route, "demo", "secret", Route) { UseChatGpt = true });
            var settings = AiSettingsStore.Resolve(path, _ => "other-secret");
            Assert.True(settings.UseChatGpt);
            Assert.Equal("", settings.ApiKey);
            Assert.DoesNotContain("secret", File.ReadAllText(path));
            Assert.Equal("https://api.openai.com/v1/responses", settings.Endpoint.AbsoluteUri);
            Assert.Equal("https://api.openai.com/v1/models", settings.ModelsEndpoint.AbsoluteUri);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"client_id\":42}")]
    [InlineData("{\"client_id\":\"client\",\"refresh_token\":\"token\"}")]
    public async Task OfflineLogoutRemovesEvenDamagedProfiles(string data)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var offline = new HttpClient(new Handler((_, _) => throw new HttpRequestException()));
            var login = new ChatGptLogin(dir.FullName, offline);
            File.WriteAllText(Path.Combine(dir.FullName, "chatgpt-session.json"), data);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => login.SignOutAsync(new(true)));
            Assert.True(login.SignedIn);
            await login.SignOutAsync(default);
            Assert.False(login.SignedIn);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("{\"type\":\"response.failed\"}")]
    [InlineData("{\"type\":\"response.incomplete\"}")]
    [InlineData("{\"type\":23}")]
    [InlineData("{\"type\":\"response.completed\",\"response\":{\"output\":[{\"type\":\"message\"}]}}")]
    public async Task InvalidEventsAreClassifiedAsBadResponses(string data)
    {
        using var service = new Assistant(new AiSettings(Route, "fixture", "key", Route),
            new Handler((_, _) => "data: " + data + "\n\n"));
        await Assert.ThrowsAsync<JsonException>(() => service.AskAsync("test", true, false, _ => "{}", default));
    }

    [Fact]
    public async Task DeniedRegistrationLeavesExistingProfileAlone()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var server = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected exchange")));
            var login = new ChatGptLogin(dir.FullName, server);
            string path = Path.Combine(dir.FullName, "chatgpt-session.json");
            File.WriteAllText(path, """{"client_id":"issued","sub":"existing"}""");
            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var url = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = login.SignInAsync(url.SetResult, stop.Token);
            var query = HttpUtility.ParseQueryString(new Uri(await url.Task.WaitAsync(stop.Token)).Query);
            Assert.Equal("issued", query["client_id"]);
            using var denied = await browser.GetAsync(query["redirect_uri"] + "?error=access_denied&state=" + query["state"], stop.Token);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
            Assert.True(login.SignedIn);
        }
        finally { dir.Delete(true); }
    }

    /// <summary>Exercise loopback state, PKCE, identity binding, refresh rotation and revocation locally.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginLifecycle(bool concurrentChange)
    {
        using var rsa = RSA.Create(2048);
        var key = rsa.ExportParameters(false);
        var jwks = new JsonArray(new JsonObject { ["kid"] = "fixture", ["n"] = Base64Url.EncodeToString(key.Modulus!),
            ["e"] = Base64Url.EncodeToString(key.Exponent!) });
        string nonce = "", challenge = "", jwt = "";
        int rotations = 0;
        using var server = new HttpClient(new Handler((request, body) =>
        {
            Assert.Equal("auth.openai.com", request.RequestUri!.Host);
            if (request.Method == HttpMethod.Get) return new JsonObject { ["keys"] = jwks.DeepClone() }.ToJsonString();
            var values = HttpUtility.ParseQueryString(body);
            Assert.Equal("issued", values["client_id"]);
            if (request.RequestUri.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
            {
                Assert.Equal("rotated", values["token"]);
                return "";
            }
            if (values["grant_type"] == "refresh_token")
            {
                rotations++;
                Assert.Equal("renew", values["refresh_token"]);
                return """{"token_type":"Bearer","access_token":"valid","refresh_token":"rotated","expires_in":3600}""";
            }
            Assert.Equal(challenge, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(values["code_verifier"]!))));
            var claims = new JsonObject { ["nonce"] = nonce, ["sub"] = "subject", ["iss"] = "https://auth.openai.com",
                ["aud"] = "issued", ["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 };
            string signed = Base64Url.EncodeToString("""{"alg":"RS256","kid":"fixture"}"""u8) + "." +
                Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString()));
            jwt = signed + "." + Base64Url.EncodeToString(rsa.SignData(Encoding.ASCII.GetBytes(signed),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            return new JsonObject { ["token_type"] = "Bearer", ["access_token"] = "short", ["refresh_token"] = "renew",
                ["scope"] = "resource.invoke chatgpt.tokens.use.direct", ["id_token"] = jwt, ["expires_in"] = 10 }.ToJsonString();
        }));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var profile = new ChatGptLogin(dir.FullName, server);
            string session = Path.Combine(dir.FullName, "chatgpt-session.json");
            File.WriteAllText(session, "{");
            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var url = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = profile.SignInAsync(url.SetResult, stop.Token);
            var query = HttpUtility.ParseQueryString(new Uri(await url.Task.WaitAsync(stop.Token)).Query);
            Assert.Equal("dynamic_agent_client", query["client_id"]);
            nonce = query["nonce"]!;
            challenge = query["code_challenge"]!;
            string callback = query["redirect_uri"] + "?client_id=issued&code=fixture&state=";
            using var rejected = await browser.GetAsync(callback + "wrong", stop.Token);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            if (concurrentChange) File.WriteAllText(session, "replaced");
            using var accepted = await browser.GetAsync(callback + query["state"], stop.Token);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            Assert.Equal("Oak — You can return to the editor.", await accepted.Content.ReadAsStringAsync(stop.Token));
            if (concurrentChange)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
                Assert.Equal("replaced", File.ReadAllText(session));
                return;
            }
            await pending;
            Assert.DoesNotContain("id_token", File.ReadAllText(session));
            Assert.Throws<InvalidDataException>(() => ChatGptLogin.Verify(jwt, jwks, "issued", "wrong"));
            Assert.Throws<InvalidDataException>(() => ChatGptLogin.Verify(jwt, jwks, "wrong", nonce));
            Assert.Equal("valid", await profile.AccessAsync(stop.Token));
            Assert.Equal("valid", await profile.AccessAsync(stop.Token));
            Assert.Equal(1, rotations);
            await profile.SignOutAsync(stop.Token);
            Assert.False(profile.SignedIn);
        }
        finally { dir.Delete(true); }
    }
}
