using Oak.Application;
using Quercus;
using Xunit;

public sealed class ProjectPreferenceTests
{
    [Fact]
    public void SetupVersionIsIndependentOfLegacyAssistantAndSurvivesPreferenceEdits()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(root.FullName, "preferences.json");
            File.WriteAllText(Path.Combine(root.FullName, "assistant-setup-v1"), "1");
            Assert.True(EditorPreferences.Read(path).NeedsSetup);
            new EditorPreferences(Language: "fr", AutoProxy: true).Save(path);
            var old = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            old.Remove("setupVersion");
            old.Remove("previewDivisor");
            File.WriteAllText(path, old.ToJsonString());
            var pending = EditorPreferences.Read(path);
            Assert.True(pending.NeedsSetup);
            Assert.Equal(0, pending.SetupVersion);
            foreach (int divisor in new[] { 1, 2, 4 })
            {
                var completed = pending.CompleteSetup(divisor, true, false, true);
                completed.Save(path);
                var read = EditorPreferences.Read(path);
                Assert.Equal(completed, read);
                Assert.Equal("fr", read.Language);
                Assert.False(read.AutoProxy);
                Assert.True(read.UseProxyMedia);
                Assert.False(read.NeedsSetup);
                Assert.Equal(1, read.SetupVersion);
                Assert.Equal(divisor, read.PreviewDivisor);
                (read with { Grid = true }).Save(path);
                Assert.False(EditorPreferences.Read(path).NeedsSetup);
            }
            Assert.Throws<ArgumentException>(() => pending.CompleteSetup(3, true, true, true).Save(path));
            File.WriteAllText(path, """{"setupVersion":2}""");
            Assert.False(EditorPreferences.Read(path).NeedsSetup);
        }
        finally { root.Delete(true); }
    }

    /// <summary>Round transition timing in sequence frame units.</summary>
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

    /// <summary>Validate timing before submitting native commands.</summary>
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

    /// <summary>Keep older preference files compatible with project timing fields.</summary>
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
