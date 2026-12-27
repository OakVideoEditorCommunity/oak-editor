using Oak.Application;
using Xunit;

public class EditorOptionsTests
{
    /// <summary>Keep ordinary startup independent of extensions.</summary>
    [Fact]
    public void DefaultDoesNotLaunchAnExtension()
    {
        Assert.Null(EditorOptions.Parse([]).ReadManifest);
        var options = EditorOptions.Parse(["--ofx", "file.toml"]);
        Assert.Null(options.ReadManifest);
        Assert.Equal(["--ofx", "file.toml"], options.Remaining);
    }

    /// <summary>Treat the manifest path literally.</summary>
    [Fact]
    public void OneExplicitPathIsResolvedWithoutShellExpansion()
    {
        string path = Path.Combine("插件 $HOME", "plugin.toml");
        var options = EditorOptions.Parse(["--ofx", "--opp-read", path, "tail"]);
        Assert.Equal(Path.GetFullPath(path), options.ReadManifest);
        Assert.Equal(["--ofx", "tail"], options.Remaining);
    }

    /// <summary>Retain unrelated options when selecting SDR.</summary>
    [Fact]
    public void SdrIsExplicitAndPreservesOtherOptions()
    {
        Assert.False(EditorOptions.Parse([]).SdrPreview);
        var args = EditorOptions.Parse(["--ofx", "--sdr-preview", "--opp-read", "p"]);
        Assert.True(args.SdrPreview);
        Assert.False(args.AllowEdits);
        Assert.Equal(["--ofx"], args.Remaining);
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-edit", "--sdr-preview"]));
    }

    /// <summary>Require explicit edit capability.</summary>
    [Fact]
    public void EditingRequiresOneExplicitSwitch()
    {
        Assert.False(EditorOptions.Parse(["--opp-read", "p"]).AllowEdits);
        Assert.True(EditorOptions.Parse(["--opp-edit", "p"]).AllowEdits);
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "a", "--opp-edit", "b"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-edit", "a", "--opp-read", "b"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-edit"]));
    }

    /// <summary>Reject incomplete or ambiguous launch arguments.</summary>
    [Fact]
    public void MissingAmbiguousOrRepeatedOptionsFailClosed()
    {
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", " "]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "--ofx"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "a", "--opp-read", "b"]));
    }

    /// <summary>Enable discovery for ordinary desktop launches.</summary>
    [Fact]
    public void NormalGuiDiscoversOpenFxUnlessDisabled()
    {
        Assert.Equal(OpenFxStartup.Automatic, EditorOptions.Parse([]).OpenFx);
        Assert.Equal(OpenFxStartup.Automatic, EditorOptions.Parse(["--new-project"]).OpenFx);
        var options = EditorOptions.Parse(["--no-ofx", "--new-project"]);
        Assert.Equal(OpenFxStartup.Disabled, options.OpenFx);
        Assert.Equal(["--new-project"], options.Remaining);
    }

    /// <summary>Keep explicit and smoke startup policies distinct.</summary>
    [Fact]
    public void ExplicitOpenFxAndSmokeKeepTheirStartupPolicy()
    {
        Assert.Equal(OpenFxStartup.Required, EditorOptions.Parse(["--ofx"]).OpenFx);
        Assert.Equal(OpenFxStartup.Required, EditorOptions.Parse(["--smoke", "ofx"]).OpenFx);
        Assert.Equal(EditorOptions.Parse([]).OpenFx, EditorOptions.Parse(["--smoke", "ofx-auto"]).OpenFx);
        Assert.Equal(OpenFxStartup.Disabled, EditorOptions.Parse(["--smoke", "ofx-auto", "--safe-mode"]).OpenFx);
        Assert.Equal(OpenFxStartup.Disabled, EditorOptions.Parse(["--smoke", "welcome"]).OpenFx);
        var smoke = EditorOptions.Parse(["--smoke", "ofx", "--sdr-preview"]);
        Assert.Equal(OpenFxStartup.Required, smoke.OpenFx);
        Assert.Equal(["--smoke", "ofx"], smoke.Remaining);
        var disabledSmoke = EditorOptions.Parse(["--smoke", "welcome", "--no-ofx"]);
        Assert.Equal(OpenFxStartup.Disabled, disabledSmoke.OpenFx);
        Assert.Equal(["--smoke", "welcome"], disabledSmoke.Remaining);
    }

    /// <summary>Select execution and discovery modes independently.</summary>
    [Fact]
    public void OpenFxBackendIsIndependentOfDiscovery()
    {
        Assert.False(EditorOptions.Parse([]).UseOpenFxWorker);
        var worker = EditorOptions.Parse(["--ofx-worker", "--new-project"]);
        Assert.True(worker.UseOpenFxWorker);
        Assert.Equal(OpenFxStartup.Automatic, worker.OpenFx);
        Assert.Equal(["--new-project"], worker.Remaining);
        Assert.Equal(OpenFxStartup.Required, EditorOptions.Parse(["--ofx-worker", "--ofx"]).OpenFx);
        var safe = EditorOptions.Parse(["--new-project", "--safe-mode"]);
        Assert.Equal(OpenFxStartup.Disabled, safe.OpenFx);
        Assert.Equal(["--new-project"], safe.Remaining);
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--safe-mode", "--ofx"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--no-ofx", "--ofx-worker"]));
    }

    /// <summary>Reject contradictory hosting modes.</summary>
    [Fact]
    public void ConflictingOpenFxOptionsFailClosed()
    {
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--ofx", "--no-ofx"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--smoke", "ofx", "--no-ofx"]));
    }
}
