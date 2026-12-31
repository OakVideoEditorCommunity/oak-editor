using Oak.Application;
using Xunit;

public sealed class StorageTests : IDisposable
{
    [Fact]
    public void SkippingPersistsAndSuppressesOnlyTheSelectedRelease()
    {
        var file = Path.Combine(root.FullName, "preferences.json");
        var defaults = EditorPreferences.Read(file);
        Assert.True(UpdateCheck.ShouldNotify(defaults, "v0.6.5"));
        (defaults with { SkippedUpdate = "v0.6.5" }).Save(file);
        var saved = EditorPreferences.Read(file);
        Assert.False(UpdateCheck.ShouldNotify(saved, "0.6.5+build"));
        Assert.True(UpdateCheck.ShouldNotify(saved, "v0.6.6"));
        Assert.True(UpdateCheck.ShouldNotify(saved with { SkippedUpdate = "v0.6.6-rc1" }, "0.6.6"));
        (saved with { CheckUpdates = false }).Save(file);
        Assert.False(UpdateCheck.ShouldNotify(EditorPreferences.Read(file), "v0.6.6"));
    }

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    /// <summary>Remove temporary storage roots.</summary>
    public void Dispose() => root.Delete(true);

    /// <summary>Fall back when XDG roots are not usable absolute paths.</summary>
    [Fact]
    public void RelativeAndEmptyXdgValuesUseDefaults()
    {
        var data = Path.Combine(root.FullName, "data");
        var paths = OakPaths.Unix(root.FullName, key => key switch
        {
            "XDG_DATA_HOME" => data, "XDG_CACHE_HOME" => "bad", "XDG_CONFIG_HOME" => "", _ => null
        });
        Assert.Equal(Path.Combine(data, "oak"), paths.Data);
        Assert.Equal(Path.Combine(root.FullName, ".cache", "oak"), paths.Cache);
        Assert.Equal(Path.Combine(root.FullName, ".config", "oak"), paths.Config);
        Assert.Equal(Path.Combine(root.FullName, ".local", "state", "oak"), paths.State);
        var defaults = OakPaths.Unix(root.FullName, _ => null);
        Assert.Equal(Path.Combine(root.FullName, ".local", "share", "oak"), defaults.Data);
        Assert.Equal(Path.Combine(root.FullName, ".local", "share", "oak-nativeaot"), defaults.Preview);
    }

    /// <summary>Limit migration to one pass per minor version and protect existing files.</summary>
    [Fact]
    public void MigrateOncePerMinorWithoutOverwritingOrFollowingLinks()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        var legacy = root.CreateSubdirectory(".oak");
        foreach (string folder in new[] { "i18n", "plugins", "memory", "cache", "logs", "config" })
            File.WriteAllText(Path.Combine(legacy.CreateSubdirectory(folder).FullName, "a"), folder);
        Directory.CreateDirectory(paths.Preview);
        File.WriteAllText(Path.Combine(paths.Preview, "last-library"), "x");
        Directory.CreateDirectory(paths.Config);
        File.WriteAllText(Path.Combine(paths.Config, "a"), "new");
        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(legacy.FullName, "recursive"), root.FullName);
        Assert.Empty(paths.Migrate(new(0, 6)));
        Assert.Equal("cache", File.ReadAllText(Path.Combine(paths.Cache, "a")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(paths.Config, "a")));
        Assert.Equal("x", File.ReadAllText(Path.Combine(paths.State, "last-library")));
        Assert.Equal("logs", File.ReadAllText(Path.Combine(paths.State, "logs", "a")));
        Assert.False(Directory.Exists(Path.Combine(paths.Data, "recursive")));
        foreach (var folder in new[] { "i18n", "plugins", "memory" })
            Assert.Equal(folder, File.ReadAllText(Path.Combine(paths.Data, folder, "a")));
        File.WriteAllText(Path.Combine(legacy.FullName, "later"), "later");
        Assert.Empty(paths.Migrate(new(0, 6, 1)));
        Assert.False(File.Exists(Path.Combine(paths.Data, "later")));
        Assert.Empty(paths.Migrate(new(0, 7)));
        Assert.True(File.Exists(Path.Combine(paths.Data, "later")));
        File.WriteAllText(Path.Combine(legacy.FullName, "obsolete"), "obsolete");
        Assert.Empty(paths.Migrate(new(0, 8)));
        Assert.False(File.Exists(Path.Combine(paths.Data, "obsolete")));
    }

    /// <summary>Update remembered defaults only during the migration window.</summary>
    [Fact]
    public void RememberedDefaultMovesDuringTransitionOnly()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        string old = Path.Combine(paths.Config, "library.db");
        string custom = Path.Combine(root.FullName, "library.db");
        Assert.Equal(old, paths.ResolveRemembered(old, new(0, 6)));
        Directory.CreateDirectory(paths.Data);
        File.WriteAllText(paths.Library, "existing");
        Assert.Equal(paths.Library, paths.ResolveRemembered(old, new(0, 7)));
        Assert.Equal(custom, paths.ResolveRemembered(custom, new(0, 7)));
        Assert.Equal(old, paths.ResolveRemembered(old, new(0, 8)));
        string malformed = old + "\0";
        Assert.Equal(malformed, paths.ResolveRemembered(malformed, new(0, 6)));
    }

    /// <summary>Respect user selection when libraries have diverged.</summary>
    [Fact]
    public void IndependentlyEditedLibrariesKeepTheExplicitSelection()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        foreach (var dir in new[] { paths.Config, paths.Data, paths.State }) Directory.CreateDirectory(dir);
        string old = Path.Combine(paths.Config, "library.db");
        string last = Path.Combine(paths.State, "last-library");
        File.WriteAllText(old, "newer subtitles");
        File.WriteAllText(paths.Library, "different cameras");
        File.WriteAllText(last, old);
        foreach (int minor in new[] { 6, 7 })
        {
            Assert.Empty(paths.Migrate(new(0, minor)));
            Assert.Equal(old, paths.ResolveRemembered(File.ReadAllText(last), new(0, minor)));
            Assert.Equal(paths.Library, paths.ResolveRemembered(paths.Library, new(0, minor)));
            Assert.Equal("different cameras", File.ReadAllText(paths.Library));
            Assert.Equal("newer subtitles", File.ReadAllText(old));
        }
    }

    /// <summary>Retain preview and library preferences after migration ends.</summary>
    [Fact]
    public void PreviewCacheAndRememberedLibrarySurviveTheEndOfMigration()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        var cache = Path.Combine(Path.GetDirectoryName(paths.Preview)!, "cache", "oak-nativeaot");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "proxy"), "video");
        Directory.CreateDirectory(paths.Preview);
        string old = Path.Combine(root.FullName, ".oak", "library.db");
        File.WriteAllText(Path.Combine(paths.Preview, "last-library"), old);
        Directory.CreateDirectory(paths.Data);
        File.WriteAllText(paths.Library, "already copied");
        Assert.Empty(paths.Migrate(new(0, 6)));
        Assert.Equal("video", File.ReadAllText(Path.Combine(paths.Cache, "proxy")));
        Assert.Equal(paths.Library, File.ReadAllText(Path.Combine(paths.State, "last-library")));
        Assert.Equal(old, File.ReadAllText(Path.Combine(paths.Preview, "last-library")));
    }

    /// <summary>Prevent symlinks from redirecting migration.</summary>
    [Fact]
    public void LinkedRootsAndDanglingMarkersCannotRedirectMigration()
    {
        if (OperatingSystem.IsWindows()) return;
        var paths = OakPaths.Unix(root.FullName, _ => null);
        string other = root.CreateSubdirectory("external").FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Data)!);
        Directory.CreateSymbolicLink(paths.Data, other);
        File.WriteAllText(Path.Combine(root.CreateSubdirectory(".oak").FullName, "notes"), "x");
        Assert.NotEmpty(paths.Migrate(new(0, 6)));
        Assert.Empty(Directory.GetFileSystemEntries(other));
        Directory.Delete(paths.Data);
        Directory.CreateDirectory(paths.State);
        var outside = Path.Combine(other, "outside");
        File.CreateSymbolicLink(Path.Combine(paths.State, "imported-v0.6"), outside);
        Assert.NotEmpty(paths.Migrate(new(0, 6)));
        Assert.False(File.Exists(outside));
    }

    /// <summary>Deduplicate recent entries and cap absolute project paths.</summary>
    [Fact]
    public void RecentsAreBoundedUniqueAndOnlyTrackAbsoluteProjects()
    {
        var recent = new RecentProjects(root.FullName);
        // Create a fixture project name.
        string Name(int i) => Path.Combine(root.FullName, $"项目 {i}.ove");
        Assert.Empty(recent.Read());
        for (int i = 0; i < 14; i++) recent.Remember(Name(i));
        recent.Remember("relative.ove");
        recent.Remember(Path.Combine(root.FullName, "library.db"));
        recent.Remember(Name(4));
        var entries = recent.Read();
        Assert.Equal(12, entries.Count);
        Assert.Equal(Name(4), entries[0]);
        Assert.Equal(Name(13), entries[1]);
        Assert.DoesNotContain(Name(1), entries);
        Assert.Equal(entries.Count, entries.Distinct().Count());
        File.WriteAllText(Path.Combine(root.FullName, "recent-projects.json"), "{");
        Assert.Empty(recent.Read());
        recent.Clear();
        Assert.Empty(recent.Read());
    }

    /// <summary>Preserve the last valid preference file on validation failure.</summary>
    [Fact]
    public void InvalidPreferencesCannotReplaceLastGoodProfile()
    {
        var path = Path.Combine(root.FullName, "settings.json");
        var good = new EditorPreferences();
        good.Save(path);
        foreach (var invalid in new[]
        {
            good with { Language = "bad/name" }, good with { Language = new string('x', 65) },
            good with { Width = 14 }, good with { Width = 8194 }, good with { Height = 12 },
            good with { Height = 8194 }, good with { Height = 17 }, good with { Divider = 3 },
            good with { Crf = -1 }, good with { Crf = 52 }
        })
        {
            Assert.Throws<ArgumentException>(() => invalid.Save(path));
            Assert.Equal(good, EditorPreferences.Read(path));
        }
        foreach (var divider in new[] { 1, 2, 4, 8 })
        {
            var next = good with { Language = "zh_Hans-CN", Divider = divider };
            next.Save(path);
            Assert.Equal(next, EditorPreferences.Read(path));
        }
    }

    /// <summary>Protect new data from unexpected preview layouts.</summary>
    [Fact]
    public void NonstandardPreviewFilesDoNotEraseNewData()
    {
        var paths = OakPaths.Unix(root.FullName, key => key == "XDG_CONFIG_HOME"
            ? Path.Combine(root.FullName, "conf") : null);
        var old = root.CreateSubdirectory(".config/oak");
        File.WriteAllText(Path.Combine(old.FullName, "config.toml"), "v1");
        File.WriteAllText(Path.Combine(old.FullName, "shortcuts"), "v2");
        File.WriteAllText(Path.Combine(old.FullName, "unrelated-wal"), "copy");
        foreach (string folder in new[] { "state", "data", "recovery", "proxy", "mediacache" })
            File.WriteAllText(Path.Combine(old.CreateSubdirectory(folder).FullName, "file" + folder), folder);
        Assert.Empty(paths.Migrate(new(1, 0)));
        Assert.False(File.Exists(Path.Combine(paths.Config, "config.toml")));
        Assert.Empty(paths.Migrate(new(0, 7)));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(paths.Config, "config.toml")));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(paths.Config, "shortcuts")));
        Assert.Equal("copy", File.ReadAllText(Path.Combine(paths.Data, "unrelated-wal")));
        Assert.True(File.Exists(Path.Combine(paths.State, "filestate")));
        Assert.True(File.Exists(Path.Combine(paths.Data, "filedata")));
        Assert.True(File.Exists(Path.Combine(paths.State, "recovery", "filerecovery")));
        Assert.True(File.Exists(Path.Combine(paths.Cache, "proxy", "fileproxy")));
    }

    /// <summary>Keep failed imports retryable without damaging preferences.</summary>
    [Fact]
    public void RetryFailedImportAndPreservePreferencesOnInvalidEdit()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        var source = root.CreateSubdirectory(".oak");
        File.WriteAllText(Path.Combine(source.FullName, "notes"), "keep");
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Data)!);
        File.WriteAllText(paths.Data, "blocked");
        Assert.NotEmpty(paths.Migrate(new(0, 7)));
        File.Delete(paths.Data);
        Assert.Empty(paths.Migrate(new(0, 7)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(paths.Data, "notes")));
        var file = Path.Combine(paths.Config, "preferences.json");
        Assert.Equal(new EditorPreferences(), EditorPreferences.Read(file));
        var settings = new EditorPreferences("fr", 640, 360, 2, 17, false, false, true, Light: true);
        settings.Save(file);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        json.Remove("inputDevice");
        json.Remove("checkUpdates");
        json.Remove("displayBits");
        json.Remove("cacheRoot");
        json.Remove("useProxyMedia");
        json.Remove("outputDevice");
        File.WriteAllText(file, json.ToJsonString());
        Assert.Equal(settings, EditorPreferences.Read(file));
        settings = settings with { InputDevice = "麦克风", OutputDevice = "Monitor 🎧", CheckUpdates = false, DisplayBits = 8, UseDisplayProfile = false, DisplayProfilePath = Path.Combine(root.FullName, "屏幕.icc"), UseProxyMedia = false, CacheRoot = root.FullName };
        settings.Save(file);
        Assert.Equal(root.FullName, settings.CacheDirectory);
        Assert.Equal(OakPaths.Current.Cache, new EditorPreferences().CacheDirectory);
        Assert.Throws<ArgumentException>(() => (settings with { CacheRoot = "relative" }).Validate());
        Assert.Throws<ArgumentException>(() => (settings with { CacheRoot = "bad\0" }).Validate());
        Assert.Throws<DirectoryNotFoundException>(() => (settings with { CacheRoot = Path.Combine(root.FullName, "absent") }).CacheDirectory);
        Assert.Throws<ArgumentException>(() => (settings with { DisplayProfilePath = "relative.icc" }).Save(file));
        Assert.Throws<ArgumentException>(() => (settings with { DisplayProfilePath = "bad\0.icc" }).Save(file));
        Assert.Throws<ArgumentException>(() => (settings with { DisplayBits = 12 }).Save(file));
        Assert.Throws<ArgumentException>(() => (settings with { InputDevice = "bad\0" }).Save(file));
        Assert.Throws<ArgumentException>(() => (settings with { OutputDevice = "bad\0" }).Save(file));
        Assert.Throws<ArgumentException>(() => (settings with { Width = 721 }).Save(file));
        Assert.Equal(settings, EditorPreferences.Read(file));
        File.WriteAllText(file, """{"checkUpdates":false,"width":721}""");
        Assert.False(EditorPreferences.Read(file).CheckUpdates);
        File.WriteAllText(file, "{");
        Assert.Equal(new EditorPreferences(), EditorPreferences.Read(file));
    }
}
