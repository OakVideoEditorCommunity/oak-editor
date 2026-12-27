using Oak.Application;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

public sealed class AiSettingsTests : IDisposable
{
    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);

        /// <summary>Capture model discovery traffic.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return respond(request, token);
        }
    }

    private readonly string root = Path.Combine(Path.GetTempPath(), "oak-ai-tests-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(root, AiSettingsStore.FileName);

    /// <summary>Clean up the temporary settings store.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Build a configured service fixture.</summary>
    private static AiSettings Configured(string url = "https://example.invalid/v1", string key = "fixture") =>
        new(url, "manual-model", key, Assistant.ResolveEndpoint(url).AbsoluteUri);

    /// <summary>Normalize both endpoint forms.</summary>
    [Theory]
    [InlineData("https://example.invalid/v1")]
    [InlineData("https://example.invalid/v1/")]
    [InlineData("https://example.invalid/v1/chat/completions")]
    [InlineData("https://example.invalid/v1/chat/completions/")]
    public void AcceptsBaseAndChatCompletionUrls(string url)
    {
        Assert.Equal("https://example.invalid/v1/chat/completions", Assistant.ResolveEndpoint(url).AbsoluteUri);
        Assert.Equal("https://example.invalid/v1/models", Assistant.ResolveModelsEndpoint(url).AbsoluteUri);
    }

    /// <summary>Propagate authentication and cancellation to discovery.</summary>
    [Fact]
    public async Task ScansModelsWithAuthenticatedCancellableGet()
    {
        var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://example.invalid/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer fixture", request.Headers.Authorization!.ToString());
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"id":"gamma"},{"id":"alpha"},{"id":"Beta"},{"id":"alpha"},{"id":" "}]}""")
            });
        });
        using var client = new Assistant(Configured(), handler);
        Assert.Equal(new[] { "alpha", "Beta", "gamma" }, await client.ScanModelsAsync(default));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Stop the actual HTTP request on cancellation.</summary>
    [Fact]
    public async Task ModelScanCancellationReachesTransport()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(async (_, token) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        using var client = new Assistant(Configured(), handler);
        using var cancel = new CancellationTokenSource();
        var scanning = client.ScanModelsAsync(cancel.Token);
        await started.Task;
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanning);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Keep credentials on the configured origin and errors sanitized.</summary>
    [Fact]
    public async Task ModelScanDoesNotFollowRedirectsOrExposeResponseSecrets()
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://other.invalid/v1/models") },
            Content = new StringContent("fixture-secret")
        }));
        using var client = new Assistant(Configured(key: "fixture-secret"), handler);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.ScanModelsAsync(default));
        Assert.Equal("HTTP 302", error.Message);
        Assert.DoesNotContain("fixture-secret", error.Message);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Avoid embedding provider payloads in validation errors.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    public async Task InvalidModelListsFailWithoutEchoingContent(string response)
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(response) }));
        using var client = new Assistant(Configured(), handler);
        await Assert.ThrowsAnyAsync<JsonException>(() => client.ScanModelsAsync(default));
    }

    /// <summary>Check atomic writes and private file modes.</summary>
    [Fact]
    public void PersistsSeparatelyWithOwnerOnlyPermissionsAndAtomicReplacement()
    {
        var settings = Configured(key: "saved-secret");
        AiSettingsStore.Save(File, settings);
        AiSettingsStore.Save(File, settings with { Model = "replacement" });
        var loaded = AiSettingsStore.Read(File);
        Assert.Equal("replacement", loaded.Model);
        Assert.Equal("saved-secret", loaded.CredentialFor(loaded.Endpoint));
        Assert.Equal(AiSettingsStore.FileName, Path.GetFileName(File));
        Assert.Single(Directory.GetFiles(root));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(File));
        Assert.DoesNotContain("saved-secret", loaded.ToString());
    }

    /// <summary>Prevent credential reuse across service changes.</summary>
    [Fact]
    public void ChangingEndpointDropsSavedAndEnvironmentCredentials()
    {
        AiSettingsStore.Save(File, Configured(key: "saved-secret"));
        var changed = AiSettingsStore.Read(File).ChangeEndpoint("https://other.invalid/v1");
        Assert.Empty(changed.CredentialFor(changed.Endpoint));
        // Simulate endpoint-specific environment settings.
        string? Environment(string key) => key switch
        {
            "OAK_AI_BASE_URL" => "https://example.invalid/v1",
            "OAK_AI_API_KEY" => "environment-secret",
            _ => null
        };
        var resolved = AiSettingsStore.Resolve(changed, Environment);
        Assert.Empty(resolved.CredentialFor(resolved.Endpoint));
        Assert.Throws<InvalidOperationException>(() => new Assistant(resolved,
            new FakeHandler((_, _) => throw new InvalidOperationException("No request expected"))));
    }

    /// <summary>Keep process overrides out of saved preferences.</summary>
    [Fact]
    public void EnvironmentConfigurationStillWorksWithoutBeingCopiedToDisk()
    {
        // Supply transient configuration values.
        string? Environment(string key) => key switch
        {
            "OAK_AI_BASE_URL" => "https://example.invalid/v1/chat/completions",
            "OAK_AI_MODEL" => "environment-model",
            "OAK_AI_API_KEY" => "environment-secret",
            _ => null
        };
        var environment = AiSettings.FromEnvironment(Environment);
        Assert.Equal("environment-secret", environment.CredentialFor(environment.Endpoint));
        AiSettingsStore.Save(File, environment);
        Assert.Empty(AiSettingsStore.Read(File).ApiKey);
        var resolved = AiSettingsStore.Resolve(File, Environment);
        Assert.Equal("environment-model", resolved.Model);
        Assert.Equal("environment-secret", resolved.CredentialFor(resolved.Endpoint));
        Assert.DoesNotContain("environment-secret", resolved.ToString());
    }

    /// <summary>Keep execution limits independent of the credential source.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BatchLimitsSurviveRestart(bool plan)
    {
        AiSettingsStore.Save(File, new AiSettings { FrameLimit = 65, RequestBudgetMiB = 77, ToolLimit = 42, UseChatGpt = plan });
        var restored = AiSettingsStore.Resolve(File, k => k == "OAK_AI_API_KEY" ? "fixture" : null);
        Assert.Equal(77, restored.RequestBudgetMiB);
        Assert.Equal(65, restored.FrameLimit);
        Assert.Equal(42, restored.ToolLimit);
        Assert.Equal(plan, restored.UseChatGpt);
    }

    [Fact]
    public void EnforcesAssistantHistoryKeyLimitOnResolvedEndpoints()
    {
        const string prefix = "https://example.invalid/";
        const string suffix = "/chat/completions";
        int maxBaseLength = AssistantHistory.MaxKeyBytes - prefix.Length - suffix.Length;
        string atLimit = prefix + new string('a', maxBaseLength);
        string overLimit = atLimit + "a";
        string overLimitFull = overLimit + suffix;
        string overLimitPercentEncoded = prefix + new string('é', 2724);
        string overUriLimit = prefix + new string('a', 65486);
        string escapedOverFileLimit = prefix + new string('&', 11000);

        var resolved = Assistant.ResolveEndpoint(atLimit);
        Assert.Equal(AssistantHistory.MaxKeyBytes, Encoding.UTF8.GetByteCount(resolved.AbsoluteUri));
        Assert.EndsWith("/models", Assistant.ResolveModelsEndpoint(atLimit).AbsoluteUri, StringComparison.Ordinal);

        var settings = new AiSettings(atLimit, "manual-model", "saved-secret", resolved.AbsoluteUri);
        AiSettingsStore.Save(File, settings);
        var loaded = AiSettingsStore.Read(File);
        Assert.Equal(resolved.AbsoluteUri, loaded.Endpoint.AbsoluteUri);
        Assert.Empty(new AssistantHistory(Path.Combine(root, "history"), "project", loaded.Endpoint.AbsoluteUri).List());

        foreach (string invalid in new[] { overLimit, overLimitFull, overLimitPercentEncoded, overUriLimit })
        {
            var error = Assert.Throws<ArgumentException>(() => Assistant.ResolveEndpoint(invalid));
            Assert.Equal("OAK_AI_BASE_URL", error.Message);
            Assert.Throws<ArgumentException>(() => Assistant.ResolveModelsEndpoint(invalid));
        }

        string blockedFile = Path.Combine(root, "blocked-ai-settings.json");
        Assert.Throws<ArgumentException>(() => AiSettingsStore.Save(blockedFile, new AiSettings(overLimit, "manual-model")));
        Assert.False(System.IO.File.Exists(blockedFile));
        Assert.Throws<ArgumentException>(() => AiSettingsStore.Save(blockedFile, new AiSettings(escapedOverFileLimit, "manual-model")));
        Assert.False(System.IO.File.Exists(blockedFile));

        System.IO.File.WriteAllText(File, $$"""{"version":1,"baseUrl":"{{overLimit}}","model":"manual-model","apiKey":"secret","apiKeyEndpoint":"{{overLimitFull}}"}""");
        var fallback = AiSettingsStore.Read(File);
        Assert.Equal("", fallback.BaseUrl);
        Assert.Equal(Assistant.DefaultModel, fallback.Model);
        Assert.Empty(fallback.ApiKey);
    }
}
