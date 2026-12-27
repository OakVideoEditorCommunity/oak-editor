using Oak.Application;
using System.Text.Json.Nodes;
using Xunit;

public sealed class GenerationSettingsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "oak-generation-tests-" + Guid.NewGuid().ToString("N"));
    private readonly OakPaths paths;
    private string SettingsFile => Path.Combine(paths.Config, GenerationStore.FileName);

    /// <summary>Create private temporary generation settings.</summary>
    public GenerationSettingsTests()
    {
        paths = new(root, Path.Combine(root, "config"), Path.Combine(root, "data"),
            Path.Combine(root, "state"), Path.Combine(root, "cache"), Path.Combine(root, "preview"));
    }

    /// <summary>Clean up settings and workflow fixtures.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Write a local workflow for profile validation.</summary>
    private string WriteWorkflow(string text, string name = "workflow.json")
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Build a valid provider profile.</summary>
    private static GenerationProfile Profile(string provider = "openai",
        string url = "https://api.example.invalid/v1", string model = "fixture-model",
        string key = "fixture-secret", string workflow = "") =>
        new(provider, url, model, key, workflow);

    private static string ValidWorkflow => """
        {
          "3": {
            "class_type": "KSampler",
            "inputs": {
              "prompt": "{{prompt}}",
              "image": "{{image}}",
              "width": "{{width}}",
              "height": "{{height}}",
              "seconds": "{{seconds}}"
            }
          }
        }
        """;

    /// <summary>Preserve custom templates across recovery and restart.</summary>
    [Fact]
    public void CustomTemplatesSurviveRestartAndFailedUpdates()
    {
        var image = new GenerationProfile("custom", "http://localhost:8844/local", "", "", GenerationAdapter.Example(false));
        var video = new GenerationProfile("custom", "https://example.test/api", "film", "fake", GenerationAdapter.Example(true));
        var settings = new GenerationSettings(image, video);
        GenerationStore.Save(paths, settings);
        Assert.Equal(settings, GenerationStore.Load(paths));
        Assert.Throws<ArgumentException>(() => GenerationStore.Save(paths, new(image, video with { Workflow = "{}" })));
        Assert.Equal(settings, GenerationStore.Load(paths));
    }

    /// <summary>Check private atomic storage of both profiles.</summary>
    [Fact]
    public void RoundTripsProfilesAtomicallyWithOwnerOnlyPermissions()
    {
        var settings = new GenerationSettings(
            Profile("openai", "https://api.example.invalid/v1", "image-model", "image-secret"),
            Profile("gemini", "https://generativelanguage.googleapis.com/v1beta", "video-model", "video-secret"));
        GenerationStore.Save(paths, settings);
        Assert.Equal(settings, GenerationStore.Load(paths));
        Assert.Single(Directory.GetFiles(paths.Config));
        Assert.Equal(SettingsFile, Directory.GetFiles(paths.Config)[0]);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SettingsFile));
        Assert.DoesNotContain("image-secret", settings.ToString());
        Assert.DoesNotContain("video-secret", settings.Image!.ToString());
    }

    /// <summary>Restore disabled adapters without configuration.</summary>
    [Fact]
    public void DisabledProfilesRoundTripAsNull()
    {
        var settings = new GenerationSettings(null, Profile("siliconflow", "https://api.siliconflow.cn/v1"));
        GenerationStore.Save(paths, settings);
        var loaded = GenerationStore.Load(paths);
        Assert.Null(loaded.Image);
        Assert.Equal(settings.Video, loaded.Video);
        GenerationStore.Save(paths, new GenerationSettings(null, null));
        Assert.Equal(new GenerationSettings(null, null), GenerationStore.Load(paths));
    }

    /// <summary>Invalidate credentials when the service identity changes.</summary>
    [Fact]
    public void ChangingEndpointOrProviderDropsSavedKey()
    {
        var original = new GenerationSettings(
            Profile(key: "bound-secret"),
            Profile("siliconflow", "https://api.siliconflow.cn/v1", key: "video-secret"));
        GenerationStore.Save(paths, original);

        GenerationStore.Save(paths, new GenerationSettings(
            original.Image! with { Model = "new-model" }, original.Video));
        Assert.Equal("bound-secret", GenerationStore.Load(paths).Image!.ApiKey);
        Assert.Equal("video-secret", GenerationStore.Load(paths).Video!.ApiKey);

        GenerationStore.Save(paths, new GenerationSettings(
            original.Image! with { BaseUrl = "https://other.example.invalid/v1" }, original.Video));
        var moved = GenerationStore.Load(paths);
        Assert.Equal("", moved.Image!.ApiKey);
        Assert.Equal("video-secret", moved.Video!.ApiKey);

        // Restore a bound key before testing a provider-only change.
        GenerationStore.Save(paths, original);
        GenerationStore.Save(paths, new GenerationSettings(
            original.Image! with { Provider = "aliyun", BaseUrl = "https://api.example.invalid/v1" }, original.Video));
        Assert.Equal("", GenerationStore.Load(paths).Image!.ApiKey);

        GenerationStore.Save(paths, new GenerationSettings(
            original.Image! with { BaseUrl = "https://entered.example.invalid/v1", ApiKey = "new-secret" }, original.Video));
        Assert.Equal("new-secret", GenerationStore.Load(paths).Image!.ApiKey);
    }

    /// <summary>Keep untouched profile credentials on incremental saves.</summary>
    [Fact]
    public void SequentialSetupSavesKeepUnchangedProfilesAndKeys()
    {
        var original = new GenerationSettings(
            Profile(key: "image-secret"),
            Profile(key: "video-secret"));
        GenerationStore.Save(paths, original);

        var image = original.Image! with { Model = "updated-image-model" };
        GenerationStore.Save(paths, original with { Image = image });
        var afterImage = GenerationStore.Load(paths);
        Assert.Equal(image, afterImage.Image);
        Assert.Equal(original.Video, afterImage.Video);

        var video = afterImage.Video! with { Model = "updated-video-model" };
        GenerationStore.Save(paths, afterImage with { Video = video });
        var afterVideo = GenerationStore.Load(paths);
        Assert.Equal(image, afterVideo.Image);
        Assert.Equal(video, afterVideo.Video);
        Assert.Equal("image-secret", afterVideo.Image!.ApiKey);
        Assert.Equal("video-secret", afterVideo.Video!.ApiKey);
    }

    /// <summary>Discard a credential with mismatched service metadata.</summary>
    [Fact]
    public void TamperedKeyBindingIsIgnoredOnLoad()
    {
        GenerationStore.Save(paths, new GenerationSettings(Profile(key: "bound-secret"), null));
        var json = JsonNode.Parse(File.ReadAllText(SettingsFile))!.AsObject();
        json["image"]!["baseUrl"] = "https://changed.example.invalid/v1";
        File.WriteAllText(SettingsFile, json.ToJsonString());
        Assert.Equal("", GenerationStore.Load(paths).Image!.ApiKey);
    }

    /// <summary>Validate before replacing the last usable file.</summary>
    [Theory]
    [InlineData("openai", "http://example.invalid/v1", "model")]
    [InlineData("openai", "https://user:pass@example.invalid/v1", "model")]
    [InlineData("openai", "https://example.invalid/v1?key=value", "model")]
    [InlineData("openai", "https://example.invalid/v1#fragment", "model")]
    [InlineData("openai", "ftp://example.invalid/v1", "model")]
    [InlineData("openai", "https://example.invalid", "model")]
    [InlineData("openai", "https://example.invalid/v1/images", "model")]
    [InlineData("unknown", "https://example.invalid/v1", "model")]
    [InlineData("openai", "https://example.invalid/v1", "")]
    public void RejectsInvalidProfilesWithoutReplacingExistingFile(string provider, string url, string model)
    {
        Directory.CreateDirectory(paths.Config);
        File.WriteAllText(SettingsFile, "previous");
        var error = Assert.Throws<ArgumentException>(() =>
            GenerationStore.Save(paths, new GenerationSettings(Profile(provider, url, model, "fixture-secret"), null)));
        Assert.DoesNotContain("fixture-secret", error.Message);
        Assert.Equal("previous", File.ReadAllText(SettingsFile));
        Assert.Empty(Directory.GetFiles(paths.Config, "*.tmp"));
    }

    /// <summary>Allow versioned service paths on supported transports.</summary>
    [Theory]
    [InlineData("openai", "http://127.0.0.1:11434/v1", "model")]
    [InlineData("openai", "http://localhost:11434/v1/", "model")]
    [InlineData("aliyun", "https://dashscope.aliyuncs.com/compatible-mode/v1", "model")]
    [InlineData("siliconflow", "https://api.siliconflow.cn/v1", "model")]
    [InlineData("gemini", "https://generativelanguage.googleapis.com/v1beta", "model")]
    [InlineData("gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "model")]
    public void AcceptsSecureOrLoopbackRootsWithVersionPaths(string provider, string url, string model)
    {
        var settings = new GenerationSettings(Profile(provider, url, model), null);
        GenerationStore.Save(paths, settings);
        Assert.Equal(settings.Image, GenerationStore.Load(paths).Image);
    }

    /// <summary>Respect provider-specific service root conventions.</summary>
    [Fact]
    public void ValidatesProviderSpecificVideoRootsAndComfyServerRoot()
    {
        Assert.Equal("https://dashscope.aliyuncs.com/api/v1",
            RoundTrip(Profile("aliyun", "https://dashscope.aliyuncs.com/api/v1", "video-model"), video: true).BaseUrl);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta",
            RoundTrip(Profile("gemini", "https://generativelanguage.googleapis.com/v1beta", "video-model"), video: true).BaseUrl);
        Assert.Equal("http://localhost:8188", RoundTrip(Profile("comfyui", "http://localhost:8188", "",
            "", WriteWorkflow(ValidWorkflow)), video: true).BaseUrl);

        Assert.Throws<ArgumentException>(() => RoundTrip(
            Profile("aliyun", "https://dashscope.aliyuncs.com/v1", "video-model"), video: true));
        Assert.Throws<ArgumentException>(() => RoundTrip(
            Profile("gemini", "https://generativelanguage.googleapis.com/v1", "video-model"), video: true));
        Assert.Throws<ArgumentException>(() => RoundTrip(
            Profile("comfyui", "http://localhost:8188/api", "", "", WriteWorkflow(ValidWorkflow)), video: true));
        Assert.Throws<ArgumentException>(() => RoundTrip(
            Profile("openai", "https://api.example.invalid/v1", "model", "bad key"), video: false));
    }

    /// <summary>Reload the saved profile for comparison.</summary>
    private GenerationProfile RoundTrip(GenerationProfile profile, bool video)
    {
        GenerationStore.Save(paths, video ? new(null, profile) : new(profile, null));
        return (video ? GenerationStore.Load(paths).Video : GenerationStore.Load(paths).Image)!;
    }

    /// <summary>Check workflow availability and substitutions before use.</summary>
    [Fact]
    public void ValidatesComfyWorkflowPlaceholdersAndFile()
    {
        string quoted = WriteWorkflow(ValidWorkflow);
        Assert.NotNull(RoundTrip(Profile("comfyui", "http://127.0.0.1:8188", "", "", quoted), video: false));
        string bare = WriteWorkflow("""
            {"inputs":{"text":"{{prompt}}","width":{{width}},"height":{{height}},"seconds":{{seconds}}}}
            """, "bare.json");
        Assert.NotNull(RoundTrip(Profile("comfyui", "http://127.0.0.1:8188", "", "", bare), video: false));

        string unknown = WriteWorkflow("""{"inputs":{"text":"{{other}}"}}""", "unknown.json");
        Assert.Throws<ArgumentException>(() =>
            RoundTrip(Profile("comfyui", "http://127.0.0.1:8188", "", "", unknown), video: false));
        string outside = WriteWorkflow("""{"inputs":{"width":{{prompt}}}}""", "outside.json");
        Assert.Throws<ArgumentException>(() =>
            RoundTrip(Profile("comfyui", "http://127.0.0.1:8188", "", "", outside), video: false));
        string embedded = WriteWorkflow("""{"inputs":{"width":"size {{width}}"}}""", "embedded.json");
        Assert.Throws<ArgumentException>(() =>
            RoundTrip(Profile("comfyui", "http://127.0.0.1:8188", "", "", embedded), video: false));
        string malformed = WriteWorkflow("""{"inputs":{}} trailing""", "malformed.json");
        Assert.Throws<ArgumentException>(() =>
            RoundTrip(Profile("comfyui", "http://127.0.0.1:8188", "", "", malformed), video: false));
        string array = WriteWorkflow("[]", "array.json");
        Assert.Throws<ArgumentException>(() =>
            RoundTrip(Profile("comfyui", "http://127.0.0.1:8188", "", "", array), video: false));

        Assert.Throws<ArgumentException>(() => GenerationStore.Save(paths, new GenerationSettings(
            Profile("comfyui", "http://127.0.0.1:8188", "", "", "relative.json"), null)));
        Assert.Throws<ArgumentException>(() => GenerationStore.Save(paths, new GenerationSettings(
            Profile("comfyui", "http://127.0.0.1:8188", "", "", Path.Combine(root, "missing.json")), null)));
        Assert.Throws<ArgumentException>(() => GenerationStore.Save(paths, new GenerationSettings(
            Profile("comfyui", "http://127.0.0.1:8188", "", "", WriteWorkflow("{}", "workflow.txt")), null)));
        Assert.Throws<ArgumentException>(() => GenerationStore.Save(paths, new GenerationSettings(
            Profile("comfyui", "http://127.0.0.1:8188", "", "key", ""), null)));
        Assert.Throws<ArgumentException>(() => GenerationStore.Save(paths, new GenerationSettings(
            Profile("openai", "https://api.example.invalid/v1", "model", "", quoted), null)));
    }

    /// <summary>Disable generation when stored settings cannot be read.</summary>
    [Fact]
    public void InvalidStoredFileLoadsAsDisabledProfiles()
    {
        Directory.CreateDirectory(paths.Config);
        Assert.Equal(new GenerationSettings(null, null), GenerationStore.Load(paths));
        File.WriteAllText(SettingsFile, "{not json");
        Assert.Equal(new GenerationSettings(null, null), GenerationStore.Load(paths));
        File.WriteAllText(SettingsFile, """{"version":2,"image":null,"video":null}""");
        Assert.Equal(new GenerationSettings(null, null), GenerationStore.Load(paths));
        var large = new string(' ', 262145);
        File.WriteAllText(SettingsFile, large);
        Assert.Equal(new GenerationSettings(null, null), GenerationStore.Load(paths));
    }
}
