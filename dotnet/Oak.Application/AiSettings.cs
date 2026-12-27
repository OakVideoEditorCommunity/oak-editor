using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed record AiSettings
{
    /// <summary>Keep the selected model and its credential together with the service address.</summary>
    public AiSettings(string? baseUrl = "", string? model = null, string? apiKey = "",
        string? apiKeyEndpoint = "", bool apiKeyFromEnvironment = false)
    {
        BaseUrl = baseUrl?.Trim() ?? "";
        Model = model?.Trim() is { Length: > 0 } value ? value : Assistant.DefaultModel;
        ApiKey = apiKey?.Trim() ?? "";
        ApiKeyEndpoint = apiKeyEndpoint?.Trim() ?? "";
        ApiKeyFromEnvironment = apiKeyFromEnvironment;
    }

    public string BaseUrl { get; init; }
    public string Model { get; init; }
    public string ApiKey { get; init; }
    public string ApiKeyEndpoint { get; init; }
    public bool ApiKeyFromEnvironment { get; init; }
    public string EffectiveModel => string.IsNullOrWhiteSpace(Model) ? Assistant.DefaultModel : Model.Trim();
    public const int DefaultRequestMiB = 48;
    public const int MaxRequestMiB = 512;
    public int RequestBudgetMiB { get; init; } = DefaultRequestMiB;
    public const int DefaultFrames = 32;
    public const int MaxFrames = 1500;
    public int FrameLimit { get; init; } = DefaultFrames;
    public int ToolLimit { get; init; }
    public bool UseChatGpt { get; init; }
    public Uri Endpoint => UseChatGpt ? ChatGptLogin.Endpoint : Assistant.ResolveEndpoint(BaseUrl);
    public Uri ModelsEndpoint => Assistant.ResolveModelsEndpoint(Endpoint.AbsoluteUri);

    /// <summary>Return the key only for the service it was configured to authenticate.</summary>
    public string CredentialFor(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return !UseChatGpt && ApiKey.Length != 0 && ApiKeyEndpoint == endpoint.AbsoluteUri ? ApiKey : "";
    }

    /// <summary>Carry settings across an endpoint change without forwarding another service’s
    /// key.</summary>
    public AiSettings ChangeEndpoint(string? baseUrl)
    {
        var next = new AiSettings(baseUrl, Model) { RequestBudgetMiB = RequestBudgetMiB, FrameLimit = FrameLimit, ToolLimit = ToolLimit };
        if (next.Endpoint.AbsoluteUri != Endpoint.AbsoluteUri) return next;
        return this with { BaseUrl = next.BaseUrl };
    }

    /// <summary>Exclude credentials and connection details from diagnostic formatting.</summary>
    public override string ToString() => nameof(AiSettings);

    /// <summary>Read process overrides through an injectable lookup without writing them to disk.</summary>
    public static AiSettings FromEnvironment(Func<string, string?> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        string baseUrl = setting("OAK_AI_BASE_URL")?.Trim() ?? "";
        string model = setting("OAK_AI_MODEL")?.Trim() is { Length: > 0 } value
            ? value : Assistant.DefaultModel;
        string key = setting("OAK_AI_API_KEY")?.Trim() ?? "";
        string keyEndpoint = "";
        if (key.Length != 0)
        {
            try { keyEndpoint = Assistant.ResolveEndpoint(baseUrl).AbsoluteUri; }
            catch (ArgumentException) { }
        }
        return new(baseUrl, model, key, keyEndpoint, apiKeyFromEnvironment: key.Length != 0);
    }
}

public static class AiSettingsStore
{
    public const string FileName = "ai-settings.json";
    private const int MaxFileBytes = 65536;
    public static string DefaultFile => Path.Combine(OakPaths.Current.Config, FileName);

    /// <summary>Read the persisted settings under the file size and schema constraints.</summary>
    public static AiSettings Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > MaxFileBytes) throw new InvalidDataException("AI settings too large");
            if (JsonNode.Parse(stream) is not JsonObject json || ((int?)json["version"] ?? 1) != 1)
                throw new InvalidDataException("Invalid AI settings");
            var settings = new AiSettings((string?)json["baseUrl"] ?? "", (string?)json["model"],
                (string?)json["apiKey"] ?? "", (string?)json["apiKeyEndpoint"] ?? "")
            {
                RequestBudgetMiB = Math.Clamp((int?)json["requestBudgetMiB"] ?? AiSettings.DefaultRequestMiB, 1, AiSettings.MaxRequestMiB),
                FrameLimit = Math.Clamp((int?)json["frameLimit"] ?? AiSettings.DefaultFrames, 1, AiSettings.MaxFrames),
                ToolLimit = Math.Max(0, (int?)json["toolLimit"] ?? 0)
            };
            if ((bool?)json["chatGpt"] == true) return settings with
                { BaseUrl = ChatGptLogin.Endpoint.AbsoluteUri, UseChatGpt = true, ApiKey = "", ApiKeyEndpoint = "" };
            return WithoutMismatchedCredential(settings);
        }
        // Oversized, foreign-version or malformed files fall back to defaults so
        // the preferences dialog opens instead of surfacing InvalidDataException.
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or ArgumentException or FormatException
            or OverflowException or NullReferenceException)
        { return new AiSettings(); }
    }

    /// <summary>Resolve a saved configuration with environment fallback for unavailable settings.</summary>
    public static AiSettings Resolve(string file, Func<string, string?> environment) =>
        File.Exists(file) ? Resolve(Read(file), environment) : AiSettings.FromEnvironment(environment);

    /// <summary>Combine explicit preferences and environment defaults while respecting credential
    /// scope.</summary>
    public static AiSettings Resolve(AiSettings settings, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(environment);
        if (settings.UseChatGpt) return settings;
        settings = WithoutMismatchedCredential(settings);
        if (settings.CredentialFor(settings.Endpoint).Length != 0) return settings;
        string key = environment("OAK_AI_API_KEY")?.Trim() ?? "";
        if (key.Length == 0) return settings;
        Uri environmentEndpoint;
        try { environmentEndpoint = Assistant.ResolveEndpoint(environment("OAK_AI_BASE_URL")); }
        catch (ArgumentException) { return settings; }
        if (environmentEndpoint.AbsoluteUri != settings.Endpoint.AbsoluteUri) return settings;
        return settings with { ApiKey = key, ApiKeyEndpoint = settings.Endpoint.AbsoluteUri, ApiKeyFromEnvironment = true };
    }

    /// <summary>Persist the checked settings by replacing the file rather than exposing a partial
    /// write.</summary>
    public static void Save(string file, AiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var endpoint = settings.Endpoint;
        if (string.IsNullOrWhiteSpace(settings.Model) || settings.Model.Length > 256 ||
            settings.Model.Any(char.IsControl)) throw new ArgumentException("OAK_AI_MODEL");
        string key = settings.ApiKeyFromEnvironment ? "" : settings.CredentialFor(endpoint);
        if (!settings.UseChatGpt && key.Length == 0 && !settings.ApiKeyFromEnvironment && settings.ApiKey?.Trim() is { Length: > 0 } entered &&
            string.IsNullOrEmpty(settings.ApiKeyEndpoint)) key = Assistant.ValidateKey(entered);
        if (key.Length != 0) Assistant.ValidateKey(key);
        string target = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var json = new JsonObject
        {
            ["version"] = 1,
            ["requestBudgetMiB"] = Math.Clamp(settings.RequestBudgetMiB, 1, AiSettings.MaxRequestMiB),
            ["frameLimit"] = Math.Clamp(settings.FrameLimit, 1, AiSettings.MaxFrames),
            ["toolLimit"] = Math.Max(0, settings.ToolLimit),
            ["chatGpt"] = settings.UseChatGpt,
            ["baseUrl"] = settings.UseChatGpt ? endpoint.AbsoluteUri : settings.BaseUrl ?? "",
            ["model"] = settings.Model,
            ["apiKey"] = key,
            ["apiKeyEndpoint"] = key.Length == 0 ? "" : endpoint.AbsoluteUri
        }.ToJsonString();
        WritePrivate(target, json);
    }

    /// <summary>Publish complete settings and token records with owner-only Unix permissions.</summary>
    internal static void WritePrivate(string target, string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > MaxFileBytes) throw new ArgumentException("OAK_AI_BASE_URL");
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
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
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>Discard a credential that still belongs to an earlier endpoint.</summary>
    private static AiSettings WithoutMismatchedCredential(AiSettings settings)
    {
        if (settings.CredentialFor(settings.Endpoint).Length != 0) return settings;
        return settings with { ApiKey = "", ApiKeyEndpoint = "", ApiKeyFromEnvironment = false };
    }
}
