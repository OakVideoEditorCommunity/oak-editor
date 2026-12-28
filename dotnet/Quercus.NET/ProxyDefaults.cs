namespace Quercus;

public sealed unsafe partial class EditorSession
{
    private static volatile bool proxyPreviewEnabled;

    /// <summary>Process-wide preview switch. Per-footage enable flags and
    /// the original media used for export remain unchanged.</summary>
    public static void UseProxyMedia(bool enable)
    {
        var key = "UseProxyMedia"u8;
        fixed (byte* name = key)
            if (Native.core_config_set_bool(null, 0, name, (nuint)key.Length, enable ? 1 : 0) == 0)
                throw new InvalidOperationException("Cannot apply proxy preference");
        proxyPreviewEnabled = enable;
    }

    /// <summary>
    /// Set process defaults immediately before the native proxy task snapshots
    /// its parameters. Per-footage overrides remain authoritative in Quercus.
    /// </summary>
    public static void ConfigureProxies(int width, int height, int divider, int crf, bool audio)
    {
        if (width is < 16 or > 8192 || height is < 16 or > 8192 || ((width | height) & 1) != 0 ||
            divider is not (1 or 2 or 4 or 8) || crf is < 0 or > 51)
            throw new ArgumentException("Invalid proxy parameters");
        static void Set(ReadOnlySpan<byte> key, int value)
        {
            fixed (byte* name = key)
                if (Native.core_config_set_int64(null, 0, name, (nuint)key.Length, value) == 0)
                    throw new InvalidOperationException("Could not set proxy configuration");
        }
        Set("ProxyWidth"u8, width);
        Set("ProxyHeight"u8, height);
        Set("ProxyDivider"u8, divider);
        Set("ProxyCRF"u8, crf);
        var key = "ProxyIncludeAudio"u8;
        fixed (byte* name = key)
            if (Native.core_config_set_bool(null, 0, name, (nuint)key.Length, audio ? 1 : 0) == 0)
                throw new InvalidOperationException("Could not set proxy audio");
    }
}
