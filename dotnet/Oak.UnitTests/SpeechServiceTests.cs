using Oak.Application;
using Xunit;

public sealed class SpeechServiceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();

    private OakPaths Paths => new(root.FullName,
        Path.Combine(root.FullName, "config"), Path.Combine(root.FullName, "data"),
        Path.Combine(root.FullName, "state"), Path.Combine(root.FullName, "cache"),
        Path.Combine(root.FullName, "preview"));
    private string Config => Path.Combine(Paths.Config, "speech.txt");
    /// <summary>Build a speech service with isolated state.</summary>
    private SpeechService Service() => new(Paths);

    /// <summary>Clean up model and preference files.</summary>
    public void Dispose() => root.Delete(true);

    /// <summary>Create a fixture model on disk.</summary>
    private string Model()
    {
        string path = Path.Combine(root.FullName, "model.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    /// <summary>Check the initial speech configuration.</summary>
    private void AssertDefaults(SpeechService service)
    {
        Assert.Equal(Path.Combine(Paths.Data, "models", "ggml-base.bin"), service.ModelPath);
        Assert.Equal("auto", service.Language);
        Assert.False(service.Ready);
    }

    /// <summary>Keep transcription keys deterministic without modifying input.</summary>
    [Fact]
    public void CacheKeyIsStableUppercaseSha256WithoutMutatingSamples()
    {
        float[] samples = [0f, 0.5f, -0.5f, 0.25f];
        float[] original = samples.ToArray();
        const string model = "/models/base.bin:123:456";

        string key = SpeechService.Key(samples, model, "en");

        Assert.Equal(key, SpeechService.Key(original.ToArray(), model, "en"));
        Assert.Equal(original, samples);
        Assert.Equal(64, key.Length);
        Assert.Equal(key.ToUpperInvariant(), key);
        Assert.Equal(32, Convert.FromHexString(key).Length);
    }

    /// <summary>Include samples, model and language in cache identity.</summary>
    [Fact]
    public void CacheKeyChangesWithEverySampleModelAndLanguage()
    {
        float[] samples = [0.1f, 0.2f, 0.3f, 0.4f];
        const string model = "/models/base.bin:123:456";
        string key = SpeechService.Key(samples, model, "en");
        float[] changed = samples.ToArray();
        changed[^1] = 0.5f;

        Assert.NotEqual(key, SpeechService.Key(changed, model, "en"));
        Assert.NotEqual(key, SpeechService.Key(samples, model + ":other", "en"));
        Assert.NotEqual(key, SpeechService.Key(samples, model, "fr"));
    }

    /// <summary>Fit overlapping recognition segments to timeline bounds.</summary>
    [Fact]
    public void NormalizeConvertsTrimsAndClampsOverlappingCues()
    {
        var result = SpeechService.Normalize([
            (-500, 1500, "  First  "),
            (1000, 3000, " Second "),
            (4000, 6000, "Outside")
        ], 2.5);

        Assert.Equal([
            new SpeechSegment(0, 1.5, "First"),
            new SpeechSegment(1.5, 2.5, "Second")
        ], result);
    }

    /// <summary>Avoid shifting valid cues after a discarded segment.</summary>
    [Fact]
    public void NormalizeSkipsInvalidCuesWithoutAdvancingTheCursor()
    {
        var result = SpeechService.Normalize([
            (0, 2000, "First"),
            (500, 3000, " \t"),
            (500, 500, "Empty"),
            (2500, 1000, "Backward"),
            (1500, 2500, "Second"),
            (2500, 2500, "Empty"),
            (2500, 4000, " ")
        ], 4);

        Assert.Equal([
            new SpeechSegment(0, 2, "First"),
            new SpeechSegment(2, 2.5, "Second")
        ], result);
    }

    /// <summary>Preserve silence and allow an empty transcript.</summary>
    [Fact]
    public void NormalizePreservesGapsAndAcceptsNoCues()
    {
        Assert.Empty(SpeechService.Normalize([], 10));
        var result = SpeechService.Normalize([
            (250, 750, "First"),
            (1000, 2000, "Second")
        ], 10);

        Assert.Equal([
            new SpeechSegment(0.25, 0.75, "First"),
            new SpeechSegment(1, 2, "Second")
        ], result);
    }

    /// <summary>Do not persist settings merely by reading defaults.</summary>
    [Fact]
    public void DefaultsDoNotCreateConfiguration()
    {
        AssertDefaults(Service());
        Assert.False(File.Exists(Config));
    }

    /// <summary>Canonicalize language during settings persistence.</summary>
    [Theory]
    [InlineData("auto", "auto")]
    [InlineData(" EN ", "en")]
    [InlineData("ENG", "eng")]
    public void ConfigurationRoundTripsWithNormalizedLanguage(string input, string expected)
    {
        var service = Service();
        string model = Model();

        service.Configure(model, input);
        var restored = Service();

        Assert.Equal(model, service.ModelPath);
        Assert.Equal(expected, service.Language);
        Assert.True(service.Ready);
        Assert.Equal(model, restored.ModelPath);
        Assert.Equal(expected, restored.Language);
        Assert.True(restored.Ready);
        Assert.Equal(model + "\n" + expected, File.ReadAllText(Config));
        Assert.Single(Directory.GetFiles(Paths.Config));

        File.Delete(model);
        Assert.False(restored.Ready);
    }

    /// <summary>Retain the prior model on invalid updates.</summary>
    [Fact]
    public void InvalidModelPathsDoNotReplaceSavedConfiguration()
    {
        var service = Service();
        string model = Model();
        service.Configure(model, "en");
        string saved = File.ReadAllText(Config);
        string[] invalid = ["", "model.bin", Path.Combine(root.FullName, "missing.bin"),
            root.FullName, model + "\n", model + "\r"];

        foreach (string path in invalid)
            Assert.Throws<ArgumentException>(() => service.Configure(path, "fr"));

        Assert.Equal(model, service.ModelPath);
        Assert.Equal("en", service.Language);
        Assert.Equal(saved, File.ReadAllText(Config));
        Assert.Equal(model, Service().ModelPath);
        Assert.Equal("en", Service().Language);
    }

    /// <summary>Avoid creating a file for an invalid language.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("e")]
    [InlineData("engl")]
    [InlineData("en-US")]
    [InlineData("e1")]
    [InlineData("é")]
    public void InvalidLanguagesDoNotCreateConfiguration(string language)
    {
        var service = Service();

        Assert.Throws<ArgumentException>(() => service.Configure(Model(), language));

        AssertDefaults(service);
        Assert.False(File.Exists(Config));
    }

    /// <summary>Recover from malformed preferences during initialization.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("relative.bin\nen")]
    [InlineData("{model}")]
    [InlineData("{model}\nen\nextra")]
    [InlineData("{model}\nEN")]
    [InlineData("{model}\nen-US")]
    public void ConstructorIgnoresInvalidSavedConfiguration(string saved)
    {
        Directory.CreateDirectory(Paths.Config);
        string model = Path.Combine(root.FullName, "missing.bin");
        File.WriteAllText(Config, saved.Replace("{model}", model));

        AssertDefaults(Service());
    }

    /// <summary>Keep a missing model visible for repair.</summary>
    [Fact]
    public void MissingConfiguredModelRemainsSelectedButNotReady()
    {
        Directory.CreateDirectory(Paths.Config);
        string model = Path.Combine(root.FullName, "missing.bin");
        File.WriteAllText(Config, model + "\nfr");

        var service = Service();

        Assert.Equal(model, service.ModelPath);
        Assert.Equal("fr", service.Language);
        Assert.False(service.Ready);
    }

    /// <summary>Separate pending model edits from committed choices.</summary>
    [Fact]
    public void SpeechPreferenceIsOnlyActivatedOnConfirmation()
    {
        var service = Service();
        var draft = new SpeechDraft(service) { Selected = Model() };
        AssertDefaults(service);
        Assert.False(File.Exists(Config));
        draft.Save();
        Assert.Equal(draft.Selected, service.ModelPath);
        Assert.Equal(draft.Selected, Service().ModelPath);
    }
}
