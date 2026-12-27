#if OAK_WAYLAND
using Avalonia;
using Avalonia.Threading;
using Avalonia.Wayland;
using Oak.Application;
using System.Runtime.InteropServices;

namespace OakEffects;

internal sealed partial class WaylandPreview
{
    sealed record Picture(float[] Pixels, PixelSize Size, bool Pq, long Tag);
    Picture? latest;
    // UI publishes, the Wayland worker pins a snapshot from GetBufferSize through Draw.
    // A recreated surface can briefly have two renderers in flight.
    readonly List<float[]> buffers = [];
    readonly HashSet<Presenter> readers = [];
    public float[] Acquire(int length)
    {
        lock (buffers)
        {
            buffers.RemoveAll(b => b.Length != length);
            foreach (var buffer in buffers)
                if (buffer != latest?.Pixels && !readers.Any(r => r.Drawing?.Pixels == buffer))
                    return buffer;
            var allocated = GC.AllocateUninitializedArray<float>(length);
            buffers.Add(allocated);
            return allocated;
        }
    }
    long tag;
    readonly Action<int> signal;
    public WaylandSubsurfaceControl Plane
    {
        get;
    }

    public WaylandPreview(Action<int> signal)
    {
        this.signal = signal;
        Plane = new((d, s) => new Presenter(this, d, s))
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            IsVisible = false,
            IsHitTestVisible = false
        };
    }

    public void Fit(Size bounds)
    {
        if (latest is not { } frame)
            return;
        double scale = Math.Min(bounds.Width / frame.Size.Width, bounds.Height / frame.Size.Height);
        Plane.Width = frame.Size.Width * scale;
        Plane.Height = frame.Size.Height * scale;
    }

    public void Show(float[] pixels, PixelSize size, bool pq, Size bounds)
    {
        Volatile.Write(ref latest, new Picture(pixels, size, pq, ++tag));
        Fit(bounds);
        Plane.IsVisible = true;
        Plane.RequestVideoFrame();
    }

    public void Hide()
    {
        Plane.IsVisible = false;
        lock (buffers)
        {
            Volatile.Write(ref latest, null);
            buffers.Clear();
        }
    }

    sealed partial class Presenter : IWaylandSubsurfaceRenderer
    {
        [LibraryImport("oakgpu")] private static partial nint gpu_open_preview(nint display, nint surface, int sdr);
        [LibraryImport("oakgpu")] private static partial int gpu_output_mode(nint handle);
        [LibraryImport("oakgpu")] private static partial uint gpu_close(nint handle);
        [LibraryImport("oakgpu")] private static unsafe partial int gpu_preview(nint handle, float* pixels, int w, int h, int pq, long tag);
        readonly nint handle;
        readonly WaylandPreview owner;
        readonly PresentationRetry retry;
        public Picture? Drawing
        {
            get; private set;
        }

        public Presenter(WaylandPreview owner, nint display, nint surface)
        {
            this.owner = owner;
            handle = gpu_open_preview(display, surface, 0);
            if (handle == 0)
                throw new InvalidOperationException("Vulkan preview unavailable");
            retry = new(callback => Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(callback, TimeSpan.FromMilliseconds(40))),
                () => { if (owner.Plane.IsEffectivelyVisible) owner.Plane.RequestVideoFrame(); });
        }
        public bool CommitsSurface => true;
        public PixelSize GetBufferSize(PixelSize suggestedSize)
        {
            lock (owner.buffers)
            {
                owner.readers.Add(this);
                Drawing = Volatile.Read(ref owner.latest);
                return Drawing?.Size ?? suggestedSize;
            }
        }
        public unsafe void Draw(PixelSize size)
        {
            try
            {
                if (Drawing is { } frame)
                    Upload(frame);
            }
            finally { Release(); }
        }
        void Release()
        {
            lock (owner.buffers)
            {
                Drawing = null;
                owner.readers.Remove(this);
            }
        }
        unsafe void Upload(Picture frame)
        {
            int result;
            fixed (float* pixels = frame.Pixels)
                result = gpu_preview(handle, pixels, frame.Size.Width, frame.Size.Height, frame.Pq ? 1 : 0, frame.Tag);
            if (result == 1)
                return;
            if (result == 2)
            {
                retry.Defer();
                return;
            }
            if (result != 0)
                throw new InvalidOperationException($"Vulkan submission failed ({result})");
            int mode = gpu_output_mode(handle);
            Dispatcher.UIThread.Post(() => { if (owner.latest == frame) owner.signal(mode); });
        }
        public void Dispose()
        {
            Release();
            retry.Dispose();
            gpu_close(handle);
        }
    }
}
#endif
