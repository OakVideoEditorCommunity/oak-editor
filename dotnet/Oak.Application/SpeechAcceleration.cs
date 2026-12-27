namespace Oak.Application;

/// <summary>Points Linux users at optional GGML GPU transcription backends.</summary>
public static class SpeechAcceleration
{
    private static readonly string[] Backends = ["libggml-cuda.so", "libggml-vulkan.so"];

    /// <summary>Returns a localized CPU fallback tip, or null off Linux or with a local backend.</summary>
    public static string? Hint(bool chinese) => Hint(chinese, null);

    /// <summary>Uses language pack keys ui.speech.arch, ui.speech.debian and ui.speech.other.</summary>
    public static string? Hint(bool chinese, LanguagePacks? packs)
    {
        if (!OperatingSystem.IsLinux()) return null;
        return Hint(chinese, linux: true, HasBackend(), ReadOsRelease(), packs);
    }

    /// <summary>Provide built-in Linux acceleration hints without external translations.</summary>
    internal static string? Hint(bool chinese, bool linux, bool backend, string? osRelease) =>
        Hint(chinese, linux, backend, osRelease, null);

    /// <summary>Suggest an acceleration backend only when one appears to be missing.</summary>
    internal static string? Hint(bool chinese, bool linux, bool backend, string? osRelease, LanguagePacks? packs)
    {
        if (!linux || backend) return null;
        // Prefer language pack text to built-in guidance.
        string HintText(string key, string zh, string en) =>
            packs?.Get($"ui.speech.{key}", chinese ? zh : en) ?? (chinese ? zh : en);
        return Distro(osRelease) switch
        {
            "arch" => HintText("arch",
                "CPU 转写仍可使用。可选 Vulkan 加速，Arch 请运行：sudo pacman -S ggml-vulkan。安装后重启 Oak。",
                "CPU transcription still works. For optional Vulkan acceleration on Arch, run: sudo pacman -S ggml-vulkan. Restart Oak afterward."),
            "debian" => HintText("debian",
                "CPU 转写仍可使用。可选 Vulkan 加速，Debian 如可用请安装 libggml-vulkan。安装后重启 Oak。",
                "CPU transcription still works. For optional Vulkan acceleration on Debian, install libggml-vulkan if available. Restart Oak afterward."),
            _ => HintText("other",
                "CPU 转写仍可使用。可选 Vulkan 加速，请用当前发行版的包管理器安装 GGML Vulkan 包。安装后重启 Oak。",
                "CPU transcription still works. For optional Vulkan acceleration, install a GGML Vulkan package with your distro's package manager. Restart Oak afterward.")
        };
    }

    /// <summary>Check installed ggml library locations before recommending packages.</summary>
    private static bool HasBackend() =>
        Backends.Any(name => File.Exists(Path.Combine("/usr/lib/ggml", name)) ||
                             File.Exists(Path.Combine(AppContext.BaseDirectory, name)));

    /// <summary>Treat Linux release metadata as optional.</summary>
    private static string? ReadOsRelease()
    {
        try { return File.ReadAllText("/etc/os-release"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Select package guidance from the OS identity and family.</summary>
    private static string Distro(string? osRelease)
    {
        string? id = Field(osRelease, "ID");
        string? like = Field(osRelease, "ID_LIKE");
        if (id == "arch" || HasId(like, "arch")) return "arch";
        if (id == "debian" || HasId(like, "debian")) return "debian";
        return "other";
    }

    /// <summary>Read a named field without executing shell content.</summary>
    private static string? Field(string? osRelease, string name)
    {
        if (string.IsNullOrEmpty(osRelease)) return null;
        string? value = null;
        foreach (string raw in osRelease.Split('\n'))
        {
            string line = raw.Trim();
            int equals = line.IndexOf('=');
            if (equals < 1 || !string.Equals(line[..equals].Trim(), name, StringComparison.Ordinal)) continue;
            value = Unquote(line[(equals + 1)..].Trim()).ToLowerInvariant();
        }
        return value;
    }

    /// <summary>Strip matching quotes from distribution metadata.</summary>
    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\''
            ? value[1..^1] : value;

    /// <summary>Match a whole distribution ID in the family list.</summary>
    private static bool HasId(string? value, string id) =>
        value?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(id) == true;
}
