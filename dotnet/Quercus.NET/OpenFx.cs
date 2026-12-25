namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Opt into OFX dialogs on the editor UI thread before scanning.</summary>
    public static bool BindOpenFxDialogs() => Native.ofx_dialog_bind() != 0;

    /// <summary>Dispatch at most one pending dialog on the bound thread.</summary>
    public static bool PumpOpenFxDialog() => OpenFxEnabled && Native.ofx_dialog_pump() != 0;

    public static bool OpenFxEnabled { get; private set; }

    /// <summary>Call on the editor thread with rendering stopped for trusted plugin directories.
    /// Only rendering is isolated. Discovery and instance creation execute in this process.</summary>
    public static int EnableOpenFx(string worker) => StartOpenFx(worker ?? throw new ArgumentNullException(nameof(worker)));

    /// <summary>Render trusted effects in the application process. Plugin faults
    /// can terminate the editor. This uses the same render/decode threads as the worker mode.</summary>
    public static int EnableOpenFxInProcess() => StartOpenFx(null);

    private static int StartOpenFx(string? worker)
    {
        if (OpenFxEnabled)
            throw new InvalidOperationException("Initialize OpenFX before reading the effects library");
        const int pipeline = 2; // QUERCUS_RENDER_BACKEND_PIPELINE
        bool initialized;
        if (worker == null)
            initialized = Native.render_manager_init(pipeline) != 0;
        else
        {
            if (!Path.IsPathFullyQualified(worker) || !File.Exists(worker)) throw new FileNotFoundException(worker);
            var path = Utf8.GetBytes(worker);
            fixed (byte* p = path)
                initialized = Native.render_manager_init_ofx_worker(p, (nuint)path.Length) != 0;
        }
        if (!initialized)
            throw new InvalidOperationException("Restart Oak and enable OpenFX before opening the project.");
        try
        {
            // Use identical standard directories and inherited OFX_PLUGIN_PATH in both processes.
            if (Native.ofx_scan() < 0) throw new IOException("Cannot scan OpenFX plugins");
            int count = Native.ofx_register_plugin_nodes();
            if (count < 0) throw new InvalidOperationException("Cannot register OpenFX effects");
            OpenFxRender.Register();
            OpenFxEnabled = true;
            videoEffects = new(ReadVideoEffects);
            return count;
        }
        catch
        {
            Native.render_manager_shutdown();
            Native.ofx_shutdown();
            throw;
        }
    }

    private static void AddOpenFx(List<EffectType> types)
    {
        if (!OpenFxEnabled) return;
        int count = Native.effect_factory_dynamic_count();
        var known = types.Select(t => t.Id).ToHashSet();
        for (int i = 0; i < count; i++)
        {
            string context = GraphText((p, n) => Native.effect_factory_dynamic_sub_category_at(i, p, n));
            if (context is "Transition" or "Generator") continue;
            string id = GraphText((p, n) => Native.effect_factory_dynamic_type_id_at(i, p, n));
            string name = GraphText((p, n) => Native.effect_factory_dynamic_name_at(i, p, n));
            if (known.Add(id)) types.Add(new(id, $"OFX · {name} ({context})", OpenFx: true)
            {
                OpenFxGroup = GraphText((p, n) => Native.effect_factory_dynamic_grouping_at(i, p, n))
            });
        }
    }

    public double PublishOpenFxProject(ulong? sequence)
    {
        CheckAccess();
        if (!OpenFxEnabled) return 0;
        OfxProjectMetadata m;
        if (sequence is not ulong id || Native.ofx_sequence_metadata(project, id, 1, &m) == 0)
        {
            Native.ofx_clear_viewer();
            Native.ofx_set_project_metadata(1920, 1080, 0, 0, 1920, 1080, 1, 24, 1, 1);
            return 0;
        }
        Native.ofx_set_project_metadata(m.width, m.height, m.offset_x, m.offset_y, m.extent_width,
            m.extent_height, m.pixel_aspect_ratio, m.frame_rate, m.effect_duration, m.interactive);
        return m.effect_duration;
    }

    public static void PublishOpenFxTime(double seconds, double duration)
    {
        if (OpenFxEnabled) Native.ofx_set_viewer_time(seconds, 0, duration);
    }

    public static double? TakeOpenFxSeek()
    {
        double time;
        return OpenFxEnabled && Native.ofx_take_viewer_seek(&time) != 0 && double.IsFinite(time) ? time : null;
    }
}

/// <summary>One serialized preview render. A stale progress button cannot cancel the next frame.</summary>
public sealed unsafe class OpenFxRender
{
    // The C ABI routes progress and cancellation process-wide. Serialize
    // exports and previews only when they share an OpenFX host.
    internal readonly struct Lease : IDisposable
    {
        private static readonly SemaphoreSlim slot = new(1, 1);
        private readonly bool held;

        internal Lease(CancellationToken cancel)
        {
            held = EditorSession.OpenFxEnabled;
            if (held) slot.Wait(cancel);
        }

        public void Dispose()
        {
            if (held) slot.Release();
        }
    }

    private static readonly object gate = new();
    private static OpenFxRender? current;
    private double fraction = -1;
    private readonly long started = Environment.TickCount64;
    public long ElapsedMilliseconds => Environment.TickCount64 - started;
    private volatile bool cancelled;

    private OpenFxRender() { }

    internal readonly struct Scope
    {
        private readonly OpenFxRender? render;

        internal Scope(bool enabled)
        {
            render = enabled ? new OpenFxRender() : null;
            if (enabled) Volatile.Write(ref current, render);
        }

        internal void Finish()
        {
            // Detach under the same lock as Cancel before deciding whether to deliver the frame.
            if (render == null) return;
            lock (gate) Interlocked.CompareExchange(ref current, null, render);
            if (render.cancelled) throw new OperationCanceledException("OpenFX");
        }
    }

    internal static void Register() => Native.ofx_set_progress_handler(&Update, null, 0);

    // The worker sends updates without an end event. Viewer owns the lifetime under renderLock.
    // Avoid allocation, blocking, plugin string lifetimes and UI access on the IPC reader.
    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static byte Update(byte* label, byte* message, double value, nint data)
    {
        var active = Volatile.Read(ref current);
        if (active != null && double.IsFinite(value))
            Volatile.Write(ref active.fraction, Math.Clamp(value, 0, 1));
        return 1;
    }

    public static OpenFxRender? Active => Volatile.Read(ref current) is { Fraction: >= 0 } render ? render : null;
    public double Fraction => Volatile.Read(ref fraction);
    public bool Cancel()
    {
        lock (gate)
        {
            if (current != this || cancelled) return false;
            cancelled = true;
            Native.ofx_cancel_render();
            return true;
        }
    }
}
