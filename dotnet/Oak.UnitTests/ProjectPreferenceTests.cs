using Oak.Application;
using Quercus;
using Xunit;

public sealed class ProjectPreferenceTests
{
    [Fact]
    public void FreshAnd062ProfilesOfferSetupOnceAndPreserveOtherPreferences()
    {
        var defaults = new EditorPreferences();
        Assert.True(defaults.NeedsSetup && defaults.AutoProxy && defaults.UseProxyMedia && defaults.EnableGenerated);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(dir.FullName, "preferences.json");
            File.WriteAllText(Path.Combine(dir.FullName, "assistant-setup-v1"), "1");
            File.WriteAllText(file, """{"language":"fr","width":640,"height":360,"divider":1,"crf":20,"audio":true,"enabled":true,"grid":false,"autoProxy":false,"useProxyMedia":true}""");
            var old = EditorPreferences.Read(file);
            Assert.True(old.NeedsSetup);
            Assert.Equal(2, old.PreviewDivisor);
            Assert.Equal("fr", old.Language);
            foreach (var divisor in new[] { 1, 2, 4 })
            foreach (bool proxy in new[] { false, true })
            {
                var next = old.CompleteSetup(divisor, proxy);
                next.Save(file);
                var saved = EditorPreferences.Read(file);
                Assert.False(saved.NeedsSetup);
                Assert.Equal(old with { PreviewDivisor = divisor, AutoProxy = proxy, EnableGenerated = proxy,
                    UseProxyMedia = proxy, SetupVersion = EditorPreferences.CurrentSetupVersion }, saved);
            }
            Assert.Throws<ArgumentException>(() => old.CompleteSetup(3, true).Save(file));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(30, 1, 500, 8)]
    [InlineData(30000, 1001, 500, 7)]
    [InlineData(24, 1, 0, 1)]
    [InlineData(25, 1, 1000, 13)]
    [InlineData(60, 1, 60000, 1800)]
    public void TransitionUsesRoundedHalfFrames(int n, int d, int ms, int frames)
    {
        var half = EditorSession.TransitionHalf(new(n, d), ms / 1000m);
        Assert.Equal((frames * (long)d, (long)n), (half.Numerator, half.Denominator));
    }

    [Fact]
    public void BadRatesAndDurationsDoNotReachNativeEdits()
    {
        Assert.Throws<ArgumentException>(() => EditorSession.TransitionHalf(default, 1));
        foreach (var seconds in new[] { -0.1m, 60.01m })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.TransitionHalf(new(25, 1), seconds));
            Assert.Throws<ArgumentException>(() => new EditorPreferences(TransitionSeconds: seconds).Validate());
        }
        foreach (var seconds in new[] { -1, 86401 })
        {
            Assert.Throws<ArgumentException>(() => new EditorPreferences(SnapshotSeconds: seconds).Validate());
            Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.ConfigureSnapshotInterval(seconds));
        }
    }

    [Fact]
    public void ProjectTimesPersistAndOldPreferencesKeepTheirDefaults()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "prefs.json");
            foreach (var seconds in new[] { 0, 86400 })
            {
                var prefs = new EditorPreferences(AutoProxy: true, SnapshotSeconds: seconds, TransitionSeconds: 1.125m);
                prefs.Save(path);
                Assert.Equal(prefs, EditorPreferences.Read(path));
            }
            var old = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            old.Remove("transitionSeconds");
            old.Remove("snapshotSeconds");
            old.Remove("autoProxy");
            old["width"] = 1024;
            File.WriteAllText(path, old.ToJsonString());
            Assert.Equal(new EditorPreferences(Width: 1024), EditorPreferences.Read(path));
        }
        finally { root.Delete(true); }
    }
}
