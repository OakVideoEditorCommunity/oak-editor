using System.Runtime.InteropServices;

namespace Quercus;

/// <summary>Process-wide native engine binding and teardown.</summary>
public static partial class EngineLifetime
{
    public static bool SupportsPackedPreview { get; private set; }

    /// <summary>Call once before the first engine import. Keep the library loaded
    /// for the lifetime of native callbacks, worker threads and safe handles.</summary>
    public static string BindPreviewEngine()
    {
        const string name = "quercus_engine";
        string file = OperatingSystem.IsWindows() ? "quercus_engine.dll" :
            OperatingSystem.IsMacOS() ? "libquercus_engine.dylib" : "libquercus_engine.so";
        var assembly = typeof(EngineLifetime).Assembly;
        string path = Path.Combine(AppContext.BaseDirectory, file);
        // A published editor owns its engine. A managed development build can
        // instead point QUERCUS_LIB at the matching SDK.
        if (!File.Exists(path))
        {
            var sdk = Environment.GetEnvironmentVariable("QUERCUS_LIB");
            path = string.IsNullOrWhiteSpace(sdk) ? name : Path.GetFullPath(Path.Combine(sdk, file));
        }
        nint library = NativeLibrary.Load(path, assembly, null);
        // The old task functions have the same names but different signatures.
        // Check the companion exports before invoking even the first render.
        CheckExport("quercus_video_buffer_is_pq");
        supportsPlaybackSample = NativeLibrary.TryGetExport(library, "quercus_render_take_playback_sample", out _);
        SupportsPackedPreview = NativeLibrary.TryGetExport(library, "quercus_video_buffer_copy_sdr_bgra", out _);
        if (OperatingSystem.IsLinux()) CheckExport("quercus_video_buffer_take_fd");
        NativeLibrary.SetDllImportResolver(assembly, (requested, _, _) => requested == name ? library : 0);
        return path;

        void CheckExport(string symbol)
        {
            if (!NativeLibrary.TryGetExport(library, symbol, out _))
            {
                NativeLibrary.Free(library);
                throw new EntryPointNotFoundException(
                    $"Incompatible Quercus engine ({path} lacks {symbol}). Use the engine shipped with this Oak build.");
            }
        }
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
