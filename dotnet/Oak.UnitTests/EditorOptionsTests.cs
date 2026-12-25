using Oak.Application;
using Xunit;

public class EditorOptionsTests
{
    [Fact]
    public void DefaultDoesNotLaunchAnExtension()
    {
        Assert.Null(EditorOptions.Parse([]).ReadManifest);
        var options = EditorOptions.Parse(["--ofx", "file.toml"]);
        Assert.Null(options.ReadManifest);
        Assert.Equal(["--ofx", "file.toml"], options.Remaining);
    }

    [Fact]
    public void OneExplicitPathIsResolvedWithoutShellExpansion()
    {
        string path = Path.Combine("插件 $HOME", "plugin.toml");
        var options = EditorOptions.Parse(["--ofx", "--opp-read", path, "tail"]);
        Assert.Equal(Path.GetFullPath(path), options.ReadManifest);
        Assert.Equal(["--ofx", "tail"], options.Remaining);
    }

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

    [Fact]
    public void EditingRequiresOneExplicitSwitch()
    {
        Assert.False(EditorOptions.Parse(["--opp-read", "p"]).AllowEdits);
        Assert.True(EditorOptions.Parse(["--opp-edit", "p"]).AllowEdits);
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "a", "--opp-edit", "b"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-edit", "a", "--opp-read", "b"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-edit"]));
    }

    [Fact]
    public void MissingAmbiguousOrRepeatedOptionsFailClosed()
    {
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", " "]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "--ofx"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "a", "--opp-read", "b"]));
    }

    [Fact]
    public void NormalGuiDiscoversOpenFxUnlessDisabled()
    {
        Assert.Equal(OpenFxStartup.Automatic, EditorOptions.Parse([]).OpenFx);
        Assert.Equal(OpenFxStartup.Automatic, EditorOptions.Parse(["--new-project"]).OpenFx);
        var options = EditorOptions.Parse(["--no-ofx", "--new-project"]);
        Assert.Equal(OpenFxStartup.Disabled, options.OpenFx);
        Assert.Equal(["--new-project"], options.Remaining);
    }

    [Fact]
    public void ExplicitOpenFxAndSmokeKeepTheirStartupPolicy()
    {
        Assert.Equal(OpenFxStartup.Required, EditorOptions.Parse(["--ofx"]).OpenFx);
        Assert.Equal(OpenFxStartup.Required, EditorOptions.Parse(["--smoke", "ofx"]).OpenFx);
        Assert.Equal(OpenFxStartup.Disabled, EditorOptions.Parse(["--smoke", "welcome"]).OpenFx);
        var smoke = EditorOptions.Parse(["--smoke", "ofx", "--sdr-preview"]);
        Assert.Equal(OpenFxStartup.Required, smoke.OpenFx);
        Assert.Equal(["--smoke", "ofx"], smoke.Remaining);
        var disabledSmoke = EditorOptions.Parse(["--smoke", "welcome", "--no-ofx"]);
        Assert.Equal(OpenFxStartup.Disabled, disabledSmoke.OpenFx);
        Assert.Equal(["--smoke", "welcome"], disabledSmoke.Remaining);
    }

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

    [Fact]
    public void ConflictingOpenFxOptionsFailClosed()
    {
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--ofx", "--no-ofx"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--smoke", "ofx", "--no-ofx"]));
    }
}
