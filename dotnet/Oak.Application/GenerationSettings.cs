using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed record GenerationProfile(string Provider, string BaseUrl, string Model, string ApiKey, string Workflow = "")
{
    /// <summary>Exclude keys from diagnostic formatting.</summary>
    public override string ToString() => nameof(GenerationProfile);
}

public sealed record GenerationSettings(GenerationProfile? Image, GenerationProfile? Video)
{
    /// <summary>Keep nested credentials out of logs.</summary>
    public override string ToString() => nameof(GenerationSettings);
}

public static class GenerationStore
{
    public const string FileName = "generation-settings.json";
    private static readonly string[] Providers = ["openai", "aliyun", "siliconflow", "gemini", "comfyui", "runway", "replicate", "bfl", "luma", "custom"];
    private static readonly string[] StringPlaceholders = ["prompt", "image"];
    private static readonly string[] NumericPlaceholders = ["width", "height", "seconds"];

    /// <summary>Restore image and video profiles from application preferences.</summary>
    public static GenerationSettings Load(OakPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string file = FileFor(paths);
        try
        {
            if (!File.Exists(file)) return new(null, null);
            using var stream = File.OpenRead(file);
            if (stream.Length > 262144) throw new InvalidDataException("Generation settings too large");
            if (JsonNode.Parse(stream) is not JsonObject json || ((int?)json["version"] ?? 1) != 1)
                throw new InvalidDataException("Invalid generation settings");
            return new(ReadProfile(json["image"], video: false), ReadProfile(json["video"], video: true));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or FormatException or OverflowException or NullReferenceException)
        { return new(null, null); }
    }

    /// <summary>Validate previous credential bindings before replacing saved profiles.</summary>
    public static void Save(OakPaths paths, GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Validate(settings);
        var normalized = Normalize(settings);
        string file = FileFor(paths);
        var previous = ReadPrevious(file);
        var image = WithoutStaleKey(normalized.Image, previous.Image, video: false);
        var video = WithoutStaleKey(normalized.Video, previous.Video, video: true);
        var json = new JsonObject
        {
            ["version"] = 1,
            ["image"] = WriteProfile(image, video: false),
            ["video"] = WriteProfile(video, video: true)
        }.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > 262144) throw new ArgumentException("Generation settings too large");
        string target = Path.GetFullPath(file);
        string directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>Check both slots against their respective provider requirements.</summary>
    public static void Validate(GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = Normalize(settings);
        if (normalized.Image != null) ValidateProfile(normalized.Image, video: false);
        if (normalized.Video != null) ValidateProfile(normalized.Video, video: true);
    }

    /// <summary>Keep generation preferences separate from generated files.</summary>
    private static string FileFor(OakPaths paths)
    {
        if (string.IsNullOrWhiteSpace(paths.Config) || paths.Config.Contains('\0'))
            throw new ArgumentException("Invalid Oak configuration directory");
        return Path.Combine(paths.Config, FileName);
    }

    /// <summary>Normalize both slots before persistence.</summary>
    private static GenerationSettings Normalize(GenerationSettings settings) => new(
        NormalizeProfile(settings.Image), NormalizeProfile(settings.Video));

    /// <summary>Canonicalize a configured profile while preserving an empty slot.</summary>
    private static GenerationProfile? NormalizeProfile(GenerationProfile? profile) => profile == null ? null : new(
        (profile.Provider ?? "").Trim().ToLowerInvariant(),
        (profile.BaseUrl ?? "").Trim(),
        (profile.Model ?? "").Trim(),
        (profile.ApiKey ?? "").Trim(),
        (profile.Workflow ?? "").Trim());

    /// <summary>Check model and workflow requirements for the selected output kind.</summary>
    private static void ValidateProfile(GenerationProfile profile, bool video)
    {
        if (!Providers.Contains(profile.Provider, StringComparer.Ordinal))
            throw new ArgumentException("Unsupported generation provider");
        var uri = ValidateEndpoint(profile.Provider, profile.BaseUrl, video);
        if (profile.Model.Length > 256 || profile.Model.Any(char.IsControl) ||
            (profile.Provider is not ("comfyui" or "custom") && profile.Model.Length == 0))
            throw new ArgumentException("Invalid generation model");
        if (profile.ApiKey.Length > 4096 || profile.ApiKey.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new ArgumentException("Invalid generation API key");
        if (video && profile.Provider == "bfl" || !video && profile.Provider == "luma")
            throw new ArgumentException("Unsupported media type");
        if (profile.Provider == "custom")
            GenerationAdapter.Parse(profile.Workflow);
        else if (profile.Provider == "comfyui")
        {
            if (profile.Workflow.Length == 0) throw new ArgumentException("ComfyUI workflow path required");
            ValidateWorkflow(profile.Workflow);
        }
        else if (profile.Workflow.Length != 0)
            throw new ArgumentException("Unexpected workflow or template");
    }

    /// <summary>Validate the provider URI for this protocol.</summary>
    private static Uri ValidateEndpoint(string provider, string baseUrl, bool video)
    {
        if (baseUrl.Length is 0 or > 2048 || baseUrl.Contains('\\') ||
            baseUrl.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new ArgumentException("Invalid generation API root");
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Authority.Contains('@') ||
            baseUrl.Contains('?') || baseUrl.Contains('#') || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Invalid generation API root");
        if (uri.Scheme == "http")
        {
            if (!uri.IsLoopback) throw new ArgumentException("HTTPS or loopback HTTP required");
        }
        else if (uri.Scheme != "https") throw new ArgumentException("HTTPS or loopback HTTP required");
        if (uri.Host.Length == 0) throw new ArgumentException("Invalid generation API root");
        if (provider == "custom") return uri;
        string path = uri.AbsolutePath;
        if (path.Length > 1) path = path.TrimEnd('/');
        if (provider == "comfyui")
        {
            if (path != "/" && path.Length != 0)
                throw new ArgumentException("ComfyUI requires the server root URL");
        }
        else if (provider == "aliyun" && video)
        {
            if (!path.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Aliyun video API root must end with /api/v1");
        }
        else if (provider == "gemini" && video)
        {
            if (!path.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Gemini video API root must end with /v1beta");
        }
        else
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int version = Array.FindIndex(segments, IsVersionSegment);
            if (version < 0 || segments.Length - version > 2 ||
                segments.Length - version == 2 && !segments[version + 1].Equals("openai", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("API root must include a version path");
        }
        return uri;
    }

    /// <summary>Recognize version components in a service base path.</summary>
    private static bool IsVersionSegment(string segment)
    {
        if (segment.Length < 2 || (segment[0] != 'v' && segment[0] != 'V')) return false;
        int i = 1;
        while (i < segment.Length && char.IsAsciiDigit(segment[i])) i++;
        if (i == 1) return false;
        for (; i < segment.Length; i++)
            if (!char.IsAsciiLetterOrDigit(segment[i])) return false;
        return true;
    }

    /// <summary>Ignore trailing slashes when comparing service identities.</summary>
    private static string CanonicalEndpoint(Uri uri) => uri.AbsoluteUri.TrimEnd('/');

    /// <summary>Check the local workflow path before reading its content.</summary>
    private static void ValidateWorkflow(string path)
    {
        if (path.Length > 4096 || path.Contains('\0') || path.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Workflow must be an absolute JSON file path");
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Workflow must be a JSON file");
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new ArgumentException("Workflow file not found");
            if (info.Length > 4194304) throw new ArgumentException("Workflow file too large");
            ValidateWorkflowTemplate(File.ReadAllText(path));
        }
        catch (ArgumentException) { throw; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or
            InvalidOperationException or FormatException or DecoderFallbackException)
        { throw new ArgumentException("Invalid ComfyUI workflow file", error); }
    }

    /// <summary>Track JSON quoting while checking placeholders.</summary>
    private static void ValidateWorkflowTemplate(string text)
    {
        bool inString = false, escaped = false;
        int stringStart = -1;
        var strings = new List<(int Start, int End)>();
        var placeholders = new List<(int Start, int End, string Name, bool InString)>();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escaped) { escaped = false; continue; }
                if (c == '\\') { escaped = true; continue; }
                if (c == '"') { strings.Add((stringStart, i)); inString = false; continue; }
                if (c == '{' && i + 1 < text.Length && text[i + 1] == '{')
                {
                    int start = i;
                    string? name = PlaceholderAt(text, ref i, out int end);
                    if (name == null) throw new ArgumentException("Invalid workflow placeholder");
                    placeholders.Add((start, end + 2, name, true));
                }
                continue;
            }
            if (c == '"') { inString = true; stringStart = i; continue; }
            if (c == '{' && i + 1 < text.Length && text[i + 1] == '{')
            {
                int start = i;
                string? name = PlaceholderAt(text, ref i, out int end);
                if (name == null) throw new ArgumentException("Invalid workflow placeholder");
                if (StringPlaceholders.Contains(name, StringComparer.Ordinal))
                    throw new ArgumentException("String workflow placeholders must be inside JSON strings");
                placeholders.Add((start, end + 2, name, false));
                continue;
            }
        }
        if (inString) throw new ArgumentException("Invalid workflow JSON");
        foreach (var placeholder in placeholders)
        {
            if (!StringPlaceholders.Contains(placeholder.Name, StringComparer.Ordinal) &&
                !NumericPlaceholders.Contains(placeholder.Name, StringComparer.Ordinal))
                throw new ArgumentException("Unsupported workflow placeholder");
            if (placeholder.InString && NumericPlaceholders.Contains(placeholder.Name, StringComparer.Ordinal))
            {
                var owner = strings.FirstOrDefault(range => range.Start < placeholder.Start && placeholder.End <= range.End);
                if (owner.End == 0 || placeholder.Start != owner.Start + 1 || placeholder.End != owner.End)
                    throw new ArgumentException("Numeric workflow placeholder must be the whole value");
            }
        }
        string sanitized = text
            .Replace("{{prompt}}", "x", StringComparison.Ordinal)
            .Replace("{{image}}", "x", StringComparison.Ordinal)
            .Replace("{{width}}", "0", StringComparison.Ordinal)
            .Replace("{{height}}", "0", StringComparison.Ordinal)
            .Replace("{{seconds}}", "0", StringComparison.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(sanitized, new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Workflow must be a JSON object");
        }
        catch (JsonException) { throw new ArgumentException("Invalid workflow JSON"); }
    }

    /// <summary>Recognize a complete token and report its ending position.</summary>
    private static string? PlaceholderAt(string text, ref int index, out int end)
    {
        end = -1;
        int close = text.IndexOf("}}", index + 2, StringComparison.Ordinal);
        if (close < 0) return null;
        string name = text[(index + 2)..close];
        if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterLower(c))) return null;
        if (!StringPlaceholders.Contains(name, StringComparer.Ordinal) &&
            !NumericPlaceholders.Contains(name, StringComparer.Ordinal)) return null;
        index = close + 1;
        end = close;
        return name;
    }

    /// <summary>Decode one optional profile from stored JSON.</summary>
    private static GenerationProfile? ReadProfile(JsonNode? node, bool video)
    {
        if (node == null) return null;
        if (node is not JsonObject json) throw new InvalidDataException("Invalid generation profile");
        var profile = NormalizeProfile(new GenerationProfile(
            (string?)json["provider"] ?? "",
            (string?)json["baseUrl"] ?? "",
            (string?)json["model"] ?? "",
            (string?)json["apiKey"] ?? "",
            (string?)json["workflow"] ?? ""))!;
        ValidateProfile(profile, video);
        if (profile.ApiKey.Length == 0) return profile;
        string? keyProvider = (string?)json["keyProvider"];
        string? keyEndpoint = (string?)json["keyEndpoint"];
        var uri = ValidateEndpoint(profile.Provider, profile.BaseUrl, video);
        if (keyProvider != profile.Provider || keyEndpoint != CanonicalEndpoint(uri))
            return profile with { ApiKey = "" };
        return profile;
    }

    /// <summary>Serialize a profile for the selected media kind.</summary>
    private static JsonNode? WriteProfile(GenerationProfile? profile, bool video)
    {
        if (profile == null) return null;
        var uri = ValidateEndpoint(profile.Provider, profile.BaseUrl, video);
        var json = new JsonObject
        {
            ["provider"] = profile.Provider,
            ["baseUrl"] = profile.BaseUrl,
            ["model"] = profile.Model,
            ["workflow"] = profile.Workflow,
            ["apiKey"] = profile.ApiKey
        };
        if (profile.ApiKey.Length != 0)
        {
            json["keyProvider"] = profile.Provider;
            json["keyEndpoint"] = CanonicalEndpoint(uri);
        }
        return json;
    }

    private sealed record PreviousProfile(string Provider, string Endpoint, string ApiKey);
    private sealed record PreviousSettings(PreviousProfile? Image, PreviousProfile? Video);

    /// <summary>Recover previous endpoint bindings for comparison.</summary>
    private static PreviousSettings ReadPrevious(string file)
    {
        try
        {
            if (!File.Exists(file)) return new(null, null);
            using var stream = File.OpenRead(file);
            if (stream.Length > 262144 || JsonNode.Parse(stream) is not JsonObject json)
                return new(null, null);
            // Extract the previous credential scope of one profile.
            PreviousProfile? Read(JsonNode? node)
            {
                if (node is not JsonObject profile) return null;
                string provider = ((string?)profile["provider"] ?? "").Trim().ToLowerInvariant();
                string baseUrl = ((string?)profile["baseUrl"] ?? "").Trim();
                string key = ((string?)profile["apiKey"] ?? "").Trim();
                if (key.Length == 0 || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)) return null;
                return new(provider, CanonicalEndpoint(uri), key);
            }
            return new(Read(json["image"]), Read(json["video"]));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or FormatException or OverflowException)
        { return new(null, null); }
    }

    /// <summary>Drop a reused secret after a service change.</summary>
    private static GenerationProfile? WithoutStaleKey(GenerationProfile? profile, PreviousProfile? previous, bool video)
    {
        if (profile == null || profile.ApiKey.Length == 0 || previous == null) return profile;
        var uri = ValidateEndpoint(profile.Provider, profile.BaseUrl, video);
        if ((previous.Provider != profile.Provider || previous.Endpoint != CanonicalEndpoint(uri)) &&
            previous.ApiKey == profile.ApiKey)
            return profile with { ApiKey = "" };
        return profile;
    }
}
