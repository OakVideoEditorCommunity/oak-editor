using Oak.Application;
using Xunit;

public sealed class AiSettingsRecoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "oak-ai-recovery-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(root, AiSettingsStore.FileName);

    /// <summary>Isolate settings recovery from the user profile.</summary>
    public AiSettingsRecoveryTests() => Directory.CreateDirectory(root);

    /// <summary>Remove temporary configuration after the test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Check the full default configuration after recovery.</summary>
    private static void AssertDefaults(AiSettings settings) => Assert.Equal(new AiSettings(), settings);

    /// <summary>Keep preferences usable with malformed JSON.</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    [InlineData("{\"version\":2}")]
    [InlineData("{\"version\":1,\"baseUrl\":42}")]
    [InlineData("{\"version\":1,\"baseUrl\":\"http://example.invalid/v1\"}")]
    [InlineData("{")]
    public void MalformedSettingsFallBackToDefaults(string json)
    {
        System.IO.File.WriteAllText(File, json);
        AssertDefaults(AiSettingsStore.Read(File));
        AssertDefaults(AiSettingsStore.Resolve(File, _ => null));
    }

    /// <summary>Avoid loading unbounded settings into memory.</summary>
    [Fact]
    public void OversizedSettingsFallBackToDefaults()
    {
        System.IO.File.WriteAllText(File, new string(' ', 65537));
        AssertDefaults(AiSettingsStore.Read(File));
        AssertDefaults(AiSettingsStore.Resolve(File, _ => null));
    }

    /// <summary>Handle simultaneous file and environment failures.</summary>
    [Fact]
    public void MalformedSettingsWithInvalidEnvironmentStillResolveDefaults()
    {
        System.IO.File.WriteAllText(File, "{\"version\":2}");
        // Supply isolated environment overrides.
        string? Environment(string key) => key switch
        {
            "OAK_AI_BASE_URL" => "not a url",
            "OAK_AI_API_KEY" => "environment-secret",
            _ => null
        };
        AssertDefaults(AiSettingsStore.Resolve(File, Environment));
    }

    /// <summary>Keep valid user settings during recovery.</summary>
    [Fact]
    public void ValidSettingsStillLoad()
    {
        var url = "https://example.invalid/v1";
        AiSettingsStore.Save(File, new(url, "manual-model", "secret", Assistant.ResolveEndpoint(url).AbsoluteUri));
        var loaded = AiSettingsStore.Read(File);
        Assert.Equal("manual-model", loaded.Model);
        Assert.Equal("secret", loaded.CredentialFor(loaded.Endpoint));
    }
}
