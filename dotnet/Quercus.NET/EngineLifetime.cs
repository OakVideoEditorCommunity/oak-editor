namespace Quercus;

/// <summary>Process-wide teardown. All editor sessions must be closed first.</summary>
public static class EngineLifetime
{
    /// <summary>Process-wide FFmpeg receive count by decoder kind.</summary>
    public static ulong DecodedFrames(uint kind) => Native.render_decoded_frames(kind);

    /// <summary>Inspect the active adapter without initializing a GPU.</summary>
    public static unsafe string RenderAdapter()
    {
        byte* buffer = stackalloc byte[512];
        var length = Native.render_adapter_name(buffer, 512);
        return length is > 0 and <= 512 ? System.Text.Encoding.UTF8.GetString(buffer, (int)length) : "";
    }

    /// <summary>Release cached inline decoders and frames after draining render work.
    /// Any active render retains its own references.</summary>
    public static void ReleaseCachedDecoders() => Native.render_release_cached_decoders();

    /// <summary>Called only at final process exit. The GPU cannot be restarted.</summary>
    public static bool Shutdown()
    {
        Native.render_manager_shutdown();
        ReleaseCachedDecoders();
        if (EditorSession.OpenFxEnabled) Native.ofx_shutdown();
        return Native.render_gpu_shutdown() != 0;
    }
}
