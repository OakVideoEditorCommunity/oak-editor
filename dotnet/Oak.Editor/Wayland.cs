using Quercus;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Wayland;
using Oak.Application;

internal sealed class WindowBackend
{
    public static bool SdrOnly => false;
    private readonly WaylandPlatformOptions options = new();
    /// <summary>Configure Avalonia for Wayland with Skia and text shaping.</summary>
    public AppBuilder Configure(AppBuilder builder) => builder.With(options).UseWayland().UseSkia().UseHarfBuzz();
    /// <summary>Check the output mode for SDR presentation.</summary>
    internal static void CheckSdr() { }
    public bool DisplayUnavailable(Exception error) =>
        error is AvaloniaWaylandException && error.Message.Contains("Unable to connect to Wayland display", StringComparison.Ordinal);
    /// <summary>Stop Wayland presentation and release display resources.</summary>
    public void Stop() => options.ShutdownWorker();
}

internal sealed partial class Viewer
{
    private readonly WaylandSubsurfaceControl plane;
    /// <summary>Create the native presentation surface.</summary>
    private WaylandSubsurfaceControl CreatePlane() => new((d, s) => new Presenter(this, d, s));

    // The UI owns the candidate list. The compositor can hold a frame across
    // GetBufferSize and Draw (even when the window is being reparented).
    // Never recycle such a frame, the UI image, or the last successful upload.
    private readonly HashSet<Presenter> presenters = new();
    private readonly List<float[]> candidates = new(2);

    /// <summary>Forget reusable playback storage.</summary>
    partial void ClearPlaybackBuffers() => candidates.Clear();
    /// <summary>Return storage only when no presentation still references it.</summary>
    partial void ReturnPlaybackBuffer(float[] buffer)
    {
        if (candidates.Count < 2 && buffer.Length == (long)width * height * 4)
            candidates.Add(buffer);
    }

    /// <summary>Acquire reusable pixel storage for playback.</summary>
    partial void RentPlaybackBuffer(ref float[]? buffer)
    {
        int count = checked(width * height * 4);
        candidates.RemoveAll(array => array.Length != count);
        lock (presenters)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                var array = candidates[i];
                // Check whether a picture holds the same pixel array.
                bool Uses(Picture? p) => p != null && p.Frame.Pixels.Equals(new ReadOnlyMemory<float>(array));
                if (Uses(image) || Uses(eyedropperActive?.Cpu) || Uses(eyedropperPrepared?.Cpu) || presenters.Any(p => Uses(p.Drawing)) ||
                    Uses(Volatile.Read(ref shown))) continue;
                candidates.RemoveAt(i);
                buffer = array;
                return;
            }
        }
        // A miss uses RenderAsync. It allocates on the worker after acquiring
        // the render lock, so cancelled requests never queue large arrays.
    }

    /// <summary>Track the backing array for a presented frame.</summary>
    partial void RememberPlaybackBuffer(DisplayFrame frame)
    {
        if (MemoryMarshal.TryGetArray(frame.Pixels, out var segment) &&
            segment.Array is { } array && array.Length == segment.Count)
            ReturnPlaybackBuffer(array);
    }

    private sealed partial class Presenter : IWaylandSubsurfaceRenderer
    {
        /// <summary>Open a native preview for the Wayland surface.</summary>
        [LibraryImport("oakgpu")] private static partial nint gpu_open_preview(nint display, nint surface, int sdr);
        /// <summary>Query the native output mode.</summary>
        [LibraryImport("oakgpu")] private static partial int gpu_output_mode(nint handle);
        private int mode, submittedDepth;
        [LibraryImport("oakgpu")] private static partial int gpu_output_depth(nint handle);
        /// <summary>Read the presentation frame counter.</summary>
        [LibraryImport("oakgpu")] private static partial long gpu_frame_count(nint handle);
        /// <summary>Query the latest presentation feedback from the native surface.</summary>
        [LibraryImport("oakgpu")] private static partial long gpu_presented(nint handle);
        /// <summary>Close the native preview handle.</summary>
        [LibraryImport("oakgpu")] private static partial uint gpu_close(nint handle);
        /// <summary>Present a preview from host memory.</summary>
        [LibraryImport("oakgpu")] private static unsafe partial int gpu_preview(nint handle, float* pixels, int w, int h, int pq, long tag);
        /// <summary>Present a preview through a shared file descriptor.</summary>
        [LibraryImport("oakgpu")] private static unsafe partial int gpu_preview_fd(nint handle, int fd, ulong* info, int w, int h, int pq, long tag);
        private readonly nint handle;
        private readonly object identity = new();
        private VulkanImage? leased;
        /// <summary>Release the current native presentation resources.</summary>
        private void Release()
        {
            leased?.File.DangerousRelease();
            leased = null;
        }
        private readonly Viewer owner;
        private readonly PresentationRetry retry;

        /// <summary>Bind presentation retries to the viewer and Wayland surface.</summary>
        public Presenter(Viewer owner, nint display, nint surface)
        {
            this.owner = owner;
            retry = new(callback => Dispatcher.UIThread.Post(() =>
                DispatcherTimer.RunOnce(callback, TimeSpan.FromMilliseconds(40))), () =>
            {
                if (owner.plane.IsEffectivelyVisible) owner.RequestFeedback();
            });
            handle = gpu_open_preview(display, surface, App.SdrPreview ? 1 : 0);
            if (handle == 0) throw new InvalidOperationException("Vulkan preview unavailable");
        }

        public Picture? Drawing { get; private set; }
        /// <summary>Determine the backing buffer dimensions.</summary>
        public PixelSize GetBufferSize(PixelSize suggestedSize)
        {
            // Keep viewport crop and upload dimensions from the exact same UI frame.
            lock (owner.presenters)
            {
                owner.presenters.Add(this);
                Release();
                lock (owner.imageLock)
                {
                    Drawing = Volatile.Read(ref owner.image);
                    if (Drawing?.Frame.External is { } external)
                    {
                        if (Drawing.Consumer != null && Drawing.Consumer != identity)
                        {
                            var stale = Drawing;
                            Drawing = null;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (ReferenceEquals(stale, owner.image)) owner.Redraw();
                            });
                            return new(stale.Frame.Width, stale.Frame.Height);
                        }
                        Drawing.Consumer = identity;
                        bool retained = false;
                        external.File.DangerousAddRef(ref retained);
                        leased = external;
                    }
                }
            }
            return Drawing is { } p ? new(p.Frame.Width, p.Frame.Height) : new(W, H);
        }
        public bool CommitsSurface => true;
        /// <summary>Present the current picture on the native surface.</summary>
        public unsafe void Draw(PixelSize size)
        {
            var picture = Drawing;
            try { Upload(picture); }
            finally
            {
                Release();
                lock (owner.presenters) Drawing = null;
            }
        }
        /// <summary>Transfer frame data to the native presenter.</summary>
        private unsafe void Upload(Picture? picture)
        {
            if (picture == null) return;
            var frame = picture.Frame;
            fixed (ulong* info = (leased?.Metadata ?? default).Span)
            fixed (float* p = frame.Pixels.Span)
            {
                int result = leased != null
                    ? gpu_preview_fd(handle, (int)leased.File.DangerousGetHandle(), info, frame.Width, frame.Height, frame.IsPq ? 1 : 0, picture.Tag)
                    : gpu_preview(handle, p, frame.Width, frame.Height, frame.IsPq ? 1 : 0, picture.Tag);
                if (result == -9)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!owner.sharedPreview) return;
                        owner.sharedPreview = false;
                        Console.Error.WriteLine("External preview unavailable. Returning to CPU presentation.");
                        owner.Redraw();
                    });
                    return;
                }
                if (result == 1) return;
                if (result == 2) { retry.Defer(); return; }
                if (result != 0) throw new InvalidOperationException($"Vulkan submission failed ({result})");
            }
            int actual = gpu_output_mode(handle);
            int depth = gpu_output_depth(handle);
            if (mode != actual || submittedDepth != depth)
            {
                mode = actual;
                submittedDepth = depth;
                string signal = actual == 10 ? "HDR10" : "SDR";
                Console.WriteLine($"PREVIEW_SIGNAL={signal}");
                Dispatcher.UIThread.Post(() => { owner.PreviewDepth = depth; owner.output.Text = signal; });
            }
            Volatile.Write(ref owner.presentationCount, gpu_frame_count(handle));
            Volatile.Write(ref owner.presented, gpu_presented(handle));
            Volatile.Write(ref owner.shown, picture);
        }
        /// <summary>Unregister the presenter before releasing its surface and retry state.</summary>
        public void Dispose()
        {
            lock (owner.presenters) owner.presenters.Remove(this);
            Release();
            retry.Dispose();
            Volatile.Write(ref owner.shown, null);
            Volatile.Write(ref owner.presentationCount, 0);
            Volatile.Write(ref owner.presented, 0);
            Dispatcher.UIThread.Post(() => { owner.PreviewDepth = 0; owner.output.Text = ""; });
            gpu_close(handle);
        }
    }
}
