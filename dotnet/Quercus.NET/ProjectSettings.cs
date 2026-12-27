namespace Quercus;

public sealed record ProjectSettings(string Working, string Gamut, string Transfer, string Config,
    int CacheMode, string CachePath)
{
    /// <summary>Validate supported working space, output and cache combinations.</summary>
    public void Validate()
    {
        if (Working != "acescg" ||
            Gamut is not ("srgb" or "displayp3" or "bt2020") ||
            Transfer is not ("srgb" or "gamma22" or "pq" or "hlg"))
            throw new ArgumentException("Unsupported color pipeline");
        if (CacheMode is < 0 or > 2 || (CacheMode != 2 && CachePath != "") ||
            (CacheMode == 2 && (!Path.IsPathFullyQualified(CachePath) || !Directory.Exists(CachePath))))
            throw new ArgumentException("Select an existing absolute cache directory");
        if (Config != "" && (!Path.IsPathFullyQualified(Config) || !File.Exists(Config)))
            throw new ArgumentException("Select an existing absolute OCIO configuration file");
    }
}

public sealed unsafe partial class EditorSession
{
    private static long colorGeneration;
    public static long ColorGeneration => Interlocked.Read(ref colorGeneration);

    /// <summary>Drop any process-wide external OCIO configuration before opening a different project.</summary>
    public static void ResetColorConfig()
    {
        lock (renderLock)
        {
            if (Native.core_color_set_up_default_config_from(null, 0) == 0)
                throw new InvalidOperationException("Cannot restore the default OCIO configuration");
            Interlocked.Increment(ref colorGeneration);
        }
    }

    /// <summary>Read the project’s color pipeline and cache policy together.</summary>
    public ProjectSettings ReadSettings()
    {
        CheckAccess();
        int mode;
        int count = Native.project_cache_location(project, &mode, null, 0);
        if (count < 0) throw new InvalidDataException("Missing cache policy");
        string path = GraphText((p, n) => Native.project_cache_location(project, null, p, n));
        // Use the specified fallback when a setting is absent.
        string Read(string name, string fallback)
        {
            var bytes = Utf8.GetBytes(name);
            // Keep the setting name pinned throughout the native buffer query.
            int Get(byte* buffer, nuint length)
            {
                fixed (byte* key = bytes)
                    return Native.project_setting(project, key, (nuint)bytes.Length, buffer, length);
            }
            return Get(null, 0) <= 0 ? fallback : GraphText(Get);
        }
        string working = Read("workingcolorspace", "acescg").ToLowerInvariant() switch
        {
            "legacy" or "srgb" or "srgb_legacy" => "acescg", var value => value
        };
        string gamut = Read("outputgamut", "srgb").ToLowerInvariant() switch
        {
            "p3" => "displayp3", "2020" or "rec2020" => "bt2020", var value => value
        };
        string transfer = Read("outputtransfer", "srgb").ToLowerInvariant() switch
        {
            "2.2" => "gamma22", "st2084" => "pq", var value => value
        };
        return new(working, gamut, transfer, Read("ocioconfig", ""), mode, path);
    }

    // The user explicitly applies a config. Reading an untrusted OVE must never
    // silently load arbitrary external OCIO files or opt into external cache paths.
    /// <summary>Commit checked project preferences to the native session.</summary>
    public void ApplySettings(ProjectSettings settings)
    {
        CheckAccess();
        settings.Validate();
        byte[] working = Utf8.GetBytes(settings.Working), gamut = Utf8.GetBytes(settings.Gamut),
            transfer = Utf8.GetBytes(settings.Transfer), config = Utf8.GetBytes(settings.Config + "\0"),
            path = Utf8.GetBytes(settings.CachePath + "\0");
        fixed (byte* w = working, g = gamut, t = transfer, c = config, p = path, key = "ocioconfig"u8)
        lock (renderLock)
        {
            nuint length = (nuint)(config.Length - 1);
            if (Native.core_color_set_up_default_config_from(length == 0 ? null : c, length) == 0)
                throw new InvalidDataException("Quercus could not load the OCIO configuration");
            Interlocked.Increment(ref colorGeneration);
            if (Native.project_set_setting(project, key, (nuint)"ocioconfig"u8.Length, c, length) == 0 ||
                Native.project_set_working_color_space(project, w, (nuint)working.Length) == 0 ||
                Native.project_set_output_color_spec(project, g, (nuint)gamut.Length, t, (nuint)transfer.Length) == 0 ||
                Native.project_set_cache_location(project, settings.CacheMode, p, (nuint)(path.Length - 1)) == 0)
                throw new InvalidOperationException("Cannot update project settings");
        }
    }
}
