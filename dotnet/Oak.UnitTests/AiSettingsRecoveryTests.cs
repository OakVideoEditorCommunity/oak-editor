using Oak.Application;
using Xunit;

public sealed class AiSettingsRecoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "oak-ai-recovery-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(root, AiSettingsStore.FileName);

    public AiSettingsRecoveryTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private static void AssertDefaults(AiSettings settings) => Assert.Equal(new AiSettings(), settings);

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

    [Fact]
    public void OversizedSettingsFallBackToDefaults()
    {
        System.IO.File.WriteAllText(File, new string(' ', 65537));
        AssertDefaults(AiSettingsStore.Read(File));
        AssertDefaults(AiSettingsStore.Resolve(File, _ => null));
    }

    [Fact]
    public void MalformedSettingsWithInvalidEnvironmentStillResolveDefaults()
    {
        System.IO.File.WriteAllText(File, "{\"version\":2}");
        string? Environment(string key) => key switch
        {
            "OAK_AI_BASE_URL" => "not a url",
            "OAK_AI_API_KEY" => "environment-secret",
            _ => null
        };
        AssertDefaults(AiSettingsStore.Resolve(File, Environment));
    }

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
