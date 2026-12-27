using System.Text.RegularExpressions;
using Oak.Application;
using Xunit;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

public sealed class LanguagePackTests
{
    private static readonly (string Code, string Name)[] RepoPacks =
    [
        ("de", "Deutsch"),
        ("en-US", "English"),
        ("es", "Español"),
        ("fr", "Français"),
        ("ja", "日本語"),
        ("pt", "Português"),
        ("ru", "Русский"),
        ("zh-CN", "简体中文"),
    ];

    /// <summary>Validate repository packs independently of system installations.</summary>
    [Fact]
    public void RepoYamlPacksAllLoadWithoutDuplicateKeysOrSystemPacks()
    {
        var source = RepoI18nDirectory();
        var files = Directory.GetFiles(source, "*.yaml").Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(RepoPacks.Select(pack => pack.Code), files);
        foreach (string file in Directory.GetFiles(source, "*.yaml")) AssertNoDuplicateKeys(file);

        // Pass only the checked-out repository directory: system-installed packs must not affect the result.
        var catalog = new LanguagePacks([source], "en-US");
        Assert.Equal(RepoPacks.Select(pack => pack.Code), catalog.Codes);
        foreach (var (code, name) in RepoPacks)
        {
            catalog.Select(code);
            Assert.Equal(code, catalog.Active);
            Assert.Equal(name, catalog.Name(code));
            Assert.Equal(name, catalog.Get("language.name", "missing"));
        }
    }

    /// <summary>All eight repository packs must expose exactly the same top-level key set.</summary>
    [Fact]
    public void RepoYamlPacksHaveIdenticalKeySets()
    {
        var source = RepoI18nDirectory();
        var packs = RepoPacks.ToDictionary(
            pack => pack.Code,
            pack => ReadPack(Path.Combine(source, pack.Code + ".yaml")).Keys.ToHashSet(StringComparer.Ordinal));
        var expected = packs["en-US"];
        Assert.NotEmpty(expected);
        foreach (var (code, keys) in packs)
        {
            Assert.True(expected.SetEquals(keys),
                $"{code} keys differ from en-US: missing [{string.Join(", ", expected.Except(keys).Order())}], " +
                $"extra [{string.Join(", ", keys.Except(expected).Order())}]");
        }
    }

    /// <summary>New ui.* and avalonia.* strings must keep the same numeric placeholders in every language.</summary>
    [Fact]
    public void UiAndAvaloniaKeysKeepNumericPlaceholdersAcrossPacks()
    {
        var source = RepoI18nDirectory();
        var packs = RepoPacks.ToDictionary(
            pack => pack.Code,
            pack => ReadPack(Path.Combine(source, pack.Code + ".yaml")));
        var english = packs["en-US"];
        foreach (string key in english.Keys.Where(key =>
            key.StartsWith("ui.", StringComparison.Ordinal) || key.StartsWith("avalonia.", StringComparison.Ordinal)))
        {
            string expected = NumericPlaceholders(english[key]);
            foreach (var (code, pack) in packs)
            {
                Assert.True(pack.TryGetValue(key, out string? text), $"{code} is missing {key}");
                Assert.Equal(expected, NumericPlaceholders(text!));
            }
        }
    }

    private static readonly Regex NumericPlaceholder = new(@"\{(\d+)(?::[^{}]*)?\}", RegexOptions.Compiled);

    /// <summary>Returns the sorted numeric placeholder indexes, including duplicates.</summary>
    private static string NumericPlaceholders(string text) =>
        string.Join(",", NumericPlaceholder.Matches(text).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));

    /// <summary>Parse a single language fixture.</summary>
    private static Dictionary<string, string> ReadPack(string file)
    {
        using var reader = File.OpenText(file);
        var parser = new Parser(reader);
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        parser.Consume<MappingStart>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            string key = parser.Consume<Scalar>().Value;
            values[key] = parser.Consume<Scalar>().Value;
        }
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
        return values;
    }

    /// <summary>Resolve the source translation directory.</summary>
    private static string RepoI18nDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "assets", "i18n");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(dir.FullName, "Oak.sln")))
                return candidate;
        }
        throw new InvalidOperationException("Repository assets/i18n directory not found");
    }

    /// <summary>Detect repeated resource keys before merging.</summary>
    private static void AssertNoDuplicateKeys(string file)
    {
        using var reader = File.OpenText(file);
        var parser = new Parser(reader);
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        parser.Consume<MappingStart>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            string key = parser.Consume<Scalar>().Value;
            parser.Consume<Scalar>();
            Assert.True(keys.Add(key), $"{Path.GetFileName(file)} has duplicate key {key}");
        }
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
    }

    /// <summary>Require explicit localized About content.</summary>
    [Theory]
    [InlineData("de", "Über Oak")]
    [InlineData("en-US", "About Oak")]
    [InlineData("es", "Acerca de Oak")]
    [InlineData("fr", "À propos d'Oak")]
    [InlineData("ja", "Oak について")]
    [InlineData("pt", "Sobre o Oak")]
    [InlineData("ru", "О программе Oak")]
    [InlineData("zh-CN", "关于 Oak")]
    public void AboutDialogUsesBundledTranslationsWithoutEnglishFallback(string code, string title)
    {
        var catalog = new LanguagePacks([], code);
        Assert.Equal(code, catalog.Active);
        Assert.Equal(title, catalog.Get("about.title", ""));
        Assert.Equal(title + "…", catalog.Get("menu.help.about", ""));

        // Every bundled translation of these strings differs from English.
        // A missing key would otherwise silently resolve to the English value.
        foreach (string key in new[] { "about.description", "about.thanks", "about.fork_notice",
            "menu.help.bug_report", "menu.help.feedback", "update.download", "dialog.close" })
        {
            catalog.Select("en-US");
            string english = catalog.Get(key, "");
            catalog.Select(code);
            string text = catalog.Get(key, "");
            Assert.False(string.IsNullOrWhiteSpace(text), $"{code} is missing {key}");
            if (code != "en-US")
                Assert.NotEqual(english, text);
        }
    }

    /// <summary>Preserve language names and shared fallback behavior.</summary>
    [Fact]
    public void BundledRustPacksKeepTheirNamesAndUseEnglishAsFallback()
    {
        var catalog = new LanguagePacks([], "zh-Hans");
        Assert.Equal(8, catalog.Codes.Count());
        Assert.Equal("简体中文", catalog.Name("zh-CN"));
        Assert.Equal("重命名", catalog.Get("menu.edit.rename", "missing"));
        catalog.Select("fr-FR");
        Assert.Equal("fr", catalog.Active);
        Assert.NotEqual("Rename", catalog.Get("menu.edit.rename", "missing"));
        catalog.Select("unknown");
        Assert.Equal("en-US", catalog.Active);
        Assert.Equal("fallback", catalog.Get("not.found", "fallback"));
    }

    /// <summary>Merge individual overrides only after validating the full pack.</summary>
    [Fact]
    public void UserOverridesArePerKeyAndInvalidPacksAreIgnoredAsAWhole()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var system = root.CreateSubdirectory("system");
            var user = root.CreateSubdirectory("user");
            File.WriteAllText(Path.Combine(system.FullName, "test.yaml"), "language.name: Test\nmenu.edit: Foo\n");
            File.WriteAllText(Path.Combine(user.FullName, "test.yaml"), "menu.edit: 'Bar'\n");
            File.WriteAllText(Path.Combine(user.FullName, "bad.yaml"), "x: 1\nx: 2");
            File.WriteAllText(Path.Combine(user.FullName, "broken.yaml"), "x: [");
            File.WriteAllText(Path.Combine(user.FullName, "empty.yaml"), "");
            var catalog = new LanguagePacks([system.FullName, user.FullName], "test");
            Assert.Equal("Bar", catalog.Get("menu.edit", "missing"));
            Assert.Equal("Test", catalog.Name("test"));
            Assert.Equal("Rename", catalog.Get("menu.edit.rename", "missing"));
            Assert.Equal(9, catalog.Codes.Count());
            Assert.Equal(LanguagePacks.PersonalDirectory, LanguagePacks.Directories().Last());
            if (OperatingSystem.IsLinux())
            {
                Assert.Contains("/etc/oak/i18n", LanguagePacks.Directories());
                Assert.Equal(new[] { "/usr/share/oak/i18n", "/usr/local/share/oak/i18n" },
                    LanguagePacks.SystemDataDirectories(""));
                Assert.Equal(new[] { "/shared/oak/i18n", "/priority/oak/i18n" },
                    LanguagePacks.SystemDataDirectories("/priority:relative::/shared"));
            }
            Assert.All(LanguagePacks.Directories(), path => Assert.Equal("i18n", Path.GetFileName(path)));
        }
        finally { root.Delete(true); }
    }
}
