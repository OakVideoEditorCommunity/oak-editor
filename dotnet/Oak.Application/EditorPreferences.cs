using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

/// <summary>
/// User defaults are independent of an open project. An incomplete save must
/// leave the previous language and encoder settings together on disk.
/// </summary>
public sealed record EditorPreferences(string Language = "", int Width = 1280, int Height = 720,
    int Divider = 1, int Crf = 23, bool Audio = true, bool EnableGenerated = true, bool Grid = false, bool Light = false,
    string OutputDevice = "", string InputDevice = "", bool CheckUpdates = true, int DisplayBits = 10,
    bool UseProxyMedia = true, string CacheRoot = "", int SnapshotSeconds = 600, decimal TransitionSeconds = 0.5m,
    bool UseDisplayProfile = true, string DisplayProfilePath = "",
    bool StartWithPostgres = false, string PostgresBookmark = "", string LibraryService = "", string LibraryUser = "",
    string LibraryDatabase = "", bool LibraryUseService = true, bool AutoProxy = false,
    int? PreviewDivisor = null, int SetupVersion = 0, string SkippedUpdate = "")
{
    public const int CurrentSetupVersion = 1;
    public bool NeedsSetup => SetupVersion < CurrentSetupVersion;

    public EditorPreferences CompleteSetup(int divisor, bool useProxy, bool generate, bool enableGenerated) => this with
    {
        PreviewDivisor = divisor, UseProxyMedia = useProxy, AutoProxy = generate,
        EnableGenerated = enableGenerated, SetupVersion = Math.Max(SetupVersion, CurrentSetupVersion)
    };

    /// <summary>Restore preferences with defaults for fields absent from older settings.</summary>
    public static EditorPreferences Read(string file)
    {
        bool updates = true;
        string skipped = "";
        int setupVersion = 0;
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            setupVersion = (int?)json["setupVersion"] ?? 0;
            updates = (bool?)json["checkUpdates"] ?? true;
            if (json["skippedUpdate"] is JsonValue value && value.TryGetValue<string>(out var version))
                skipped = version;
            var settings = new EditorPreferences((string)json["language"]!, (int)json["width"]!, (int)json["height"]!,
                (int)json["divider"]!, (int)json["crf"]!, (bool)json["audio"]!, (bool)json["enabled"]!, (bool)json["grid"]!,
                (bool?)json["light"] ?? false, (string?)json["outputDevice"] ?? "", (string?)json["inputDevice"] ?? "",
                updates, (int?)json["displayBits"] ?? 10, (bool?)json["useProxyMedia"] ?? true,
                (string?)json["cacheRoot"] ?? "", (int?)json["snapshotSeconds"] ?? 600,
                (decimal?)json["transitionSeconds"] ?? 0.5m, (bool?)json["useDisplayProfile"] ?? true,
                (string?)json["displayProfilePath"] ?? "", (bool?)json["startWithPostgres"] ?? false,
                (string?)json["postgresBookmark"] ?? "", (string?)json["libraryService"] ?? "",
                (string?)json["libraryUser"] ?? "", (string?)json["libraryDatabase"] ?? "",
                (bool?)json["libraryUseService"] ?? true, (bool?)json["autoProxy"] ?? false,
                (int?)json["previewDivisor"], setupVersion, skipped);
            settings.Validate();
            return settings;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or FormatException or OverflowException or NullReferenceException)
        { return new(CheckUpdates: updates, SkippedUpdate: skipped, SetupVersion: setupVersion); }
    }

    /// <summary>Check persisted ranges before applying them to editor services.</summary>
    public void Validate()
    {
        if (PreviewDivisor is not (null or 1 or 2 or 4)) throw new ArgumentException("Invalid preview resolution");
        if (SnapshotSeconds is < 0 or > 86400 || TransitionSeconds is < 0 or > 60)
            throw new ArgumentException("Invalid project time settings");
        if (PostgresBookmark != "") PostgresLibrary.ValidateBookmark(PostgresBookmark);
        if (LibraryService != "") RemoteLibraryService.NormalizeAddress(LibraryService);
        // The remembered login pairs the service address with this username;
        // it is not a secret, unlike the password which stays in the keyring.
        if (LibraryUser.Any(char.IsControl)) throw new ArgumentException("Invalid service username");
        if (LibraryDatabase.Length > 63 || LibraryDatabase.Any(char.IsControl) || LibraryDatabase.Contains('/'))
            throw new ArgumentException("Invalid library database name");
        if (DisplayProfilePath == null || DisplayProfilePath.Contains('\0') ||
            DisplayProfilePath != "" && !Path.IsPathFullyQualified(DisplayProfilePath))
            throw new ArgumentException("Select an absolute ICC profile path");
        if (CacheRoot == null || CacheRoot.Contains('\0') || CacheRoot != "" && !Path.IsPathFullyQualified(CacheRoot))
            throw new ArgumentException("Select an absolute cache directory");
        if (DisplayBits is not (8 or 10)) throw new ArgumentException("Expected 8 or 10 display bits");
        if (OutputDevice == null || InputDevice == null || OutputDevice.Contains('\0') || InputDevice.Contains('\0'))
            throw new ArgumentException("Invalid audio device name");
        if (Language == null || (Language.Length != 0 && !LanguagePacks.ValidCode(Language)) ||
            Width is < 16 or > 8192 || Height is < 16 or > 8192 || ((Width | Height) & 1) != 0 ||
            Divider is not (1 or 2 or 4 or 8) || Crf is < 0 or > 51)
            throw new ArgumentException("Invalid language or proxy parameters");
    }

    public string CacheDirectory => CacheRoot == "" ? OakPaths.Current.Cache :
        Directory.Exists(CacheRoot) ? CacheRoot : throw new DirectoryNotFoundException(CacheRoot);

    /// <summary>Validate and serialize editor preferences independently of the current project.</summary>
    public void Save(string file)
    {
        Validate();
        var json = new JsonObject
        {
            ["language"] = Language, ["width"] = Width, ["height"] = Height, ["divider"] = Divider,
            ["crf"] = Crf, ["audio"] = Audio, ["enabled"] = EnableGenerated, ["grid"] = Grid, ["light"] = Light,
            ["outputDevice"] = OutputDevice, ["inputDevice"] = InputDevice, ["checkUpdates"] = CheckUpdates,
            ["skippedUpdate"] = SkippedUpdate,
            ["displayBits"] = DisplayBits, ["useProxyMedia"] = UseProxyMedia, ["cacheRoot"] = CacheRoot,
            ["snapshotSeconds"] = SnapshotSeconds, ["transitionSeconds"] = TransitionSeconds,
            ["useDisplayProfile"] = UseDisplayProfile, ["displayProfilePath"] = DisplayProfilePath,
            ["startWithPostgres"] = StartWithPostgres, ["postgresBookmark"] = PostgresBookmark,
            ["libraryService"] = LibraryService, ["libraryUser"] = LibraryUser,
            ["libraryDatabase"] = LibraryDatabase, ["libraryUseService"] = LibraryUseService, ["autoProxy"] = AutoProxy,
            ["previewDivisor"] = PreviewDivisor, ["setupVersion"] = SetupVersion
        };
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, json.ToJsonString());
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }
}
