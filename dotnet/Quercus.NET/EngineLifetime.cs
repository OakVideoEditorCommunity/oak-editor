namespace Quercus;

/// <summary>Process-wide teardown. All editor sessions must be closed first.</summary>
public static class EngineLifetime
{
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
