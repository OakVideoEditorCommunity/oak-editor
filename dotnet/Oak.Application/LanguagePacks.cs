using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Oak.Application;

/// <summary>
/// Rust and Avalonia share flat YAML translation tables. Load complete files
/// before merging so that a broken override cannot hide a valid base table.
/// Only scalar pairs are accepted. No object construction, aliases or tags.
/// </summary>
public sealed class LanguagePacks
{
    private const string English = "en-US";
    private readonly Dictionary<string, Dictionary<string, string>> packs = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string,string> EnglishEntries => packs[English];
    public string Active { get; private set; } = English;
    public IEnumerable<string> Codes => packs.Keys.Order(StringComparer.OrdinalIgnoreCase);
    /// <summary>Display each language in its own words, falling back to its code.</summary>
    public string Name(string code) => packs[code].GetValueOrDefault("language.name", code);
    /// <summary>Resolve the active translation, then English, then the caller’s built-in wording.</summary>
    public string Get(string key, string fallback) =>
        packs[Active].GetValueOrDefault(key) ?? packs[English].GetValueOrDefault(key) ?? fallback;

    public static string PersonalDirectory => Path.Combine(OakPaths.Current.Data, "i18n");

    /// <summary>Low to high priority, merged per key. Never write into the installation.</summary>
    public static IEnumerable<string> Directories()
    {
        string root = AppContext.BaseDirectory;
        yield return Path.Combine(root, "i18n");
        yield return Path.Combine(root, "..", "Resources", "i18n");
        yield return Path.Combine(root, "..", "lib", "oak-editor", "i18n");
        yield return Path.Combine(root, "..", "share", "oak", "i18n");
        if (OperatingSystem.IsWindows())
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Oak", "i18n");
        else if (OperatingSystem.IsMacOS())
            yield return "/Library/Application Support/Oak/i18n";
        else
        {
            foreach (var path in SystemDataDirectories(Environment.GetEnvironmentVariable("XDG_DATA_DIRS")))
                yield return path;
            yield return "/etc/oak/i18n";
        }
        yield return PersonalDirectory;
    }

    // XDG lists the highest-priority directory first. Load it last so it wins.
    /// <summary>Enumerate absolute XDG data roots in lookup order, using system defaults for an empty
    /// setting.</summary>
    public static IEnumerable<string> SystemDataDirectories(string? dirs) =>
        (string.IsNullOrEmpty(dirs) ? "/usr/local/share:/usr/share" : dirs)
            .Split(':', StringSplitOptions.RemoveEmptyEntries).Where(Path.IsPathFullyQualified)
            .Reverse().Select(path => Path.Combine(path, "oak", "i18n"));

    /// <summary>Load bundled language data and external overrides before resolving the requested
    /// locale.</summary>
    public LanguagePacks(IEnumerable<string> paths, string requested, string prefix = "Oak.i18n.")
    {
        var assembly = typeof(LanguagePacks).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            Merge(name[prefix.Length..^5], reader);
        }
        foreach (var directory in paths.Distinct())
        {
            try
            {
                if (!Directory.Exists(directory)) continue;
                foreach (var file in Directory.EnumerateFiles(directory, "*.yaml").Order(StringComparer.Ordinal))
                {
                    try
                    {
                        var code = Path.GetFileNameWithoutExtension(file);
                        if (!ValidCode(code) || new FileInfo(file).Length > 4_194_304) continue;
                        using var reader = File.OpenText(file);
                        Merge(code, reader);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or YamlException or InvalidDataException)
                    { Console.Error.WriteLine($"Skipping language pack {file} ({ex.GetType().Name})"); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Console.Error.WriteLine($"Cannot read language directory {directory}"); }
        }
        Select(requested);
    }

    /// <summary>Restrict language codes to short filename-safe identifiers.</summary>
    public static bool ValidCode(string code) => code.Length is > 0 and <= 64 &&
        code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Resolve an explicit locale or the UI culture against the available packs.</summary>
    public void Select(string requested)
    {
        string code = requested.Length == 0 ? CultureInfo.CurrentUICulture.Name : requested;
        string language = code.Split('-', '_')[0];
        Active = packs.ContainsKey(code) ? code : packs.ContainsKey(language) ? language :
            language.Equals("zh", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : English;
    }

    /// <summary>Merge YAML entries under one language code while retaining the other packs.</summary>
    private void Merge(string code, TextReader input)
    {
        var parser = new Parser(input);
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        parser.Consume<MappingStart>();
        var table = new Dictionary<string, string>();
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>().Value;
            var value = parser.Consume<Scalar>().Value;
            if (!table.TryAdd(key, value)) throw new InvalidDataException("Duplicate translation key");
        }
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
        if (!packs.TryGetValue(code, out var current)) packs[code] = current = [];
        foreach (var pair in table) current[pair.Key] = pair.Value;
    }
}
