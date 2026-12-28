using System.Runtime.InteropServices;
using Avalonia.Platform;
using Oak.Application;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Quercus;

internal sealed class WindowBackend
{
    public bool DisplayUnavailable(Exception error) => false;
    public static bool SdrOnly => true;
    public AppBuilder Configure(AppBuilder builder)
    {
        if (OperatingSystem.IsWindows())
            NativeLibrary.SetDllImportResolver(typeof(LibrarySnapshot).Assembly,
                (name, assembly, _) => name == "sqlite3"
                    ? NativeLibrary.Load("winsqlite3.dll", assembly, DllImportSearchPath.System32) : 0);
        EditorSession.ResetColorConfig();
        return builder.UsePlatformDetect().UseHarfBuzz();
    }
    public void Stop() { }

    internal static void CheckSdr()
    {
        float[] pq = [.58069f, .58069f, .58069f, 1];
        var result = EditorSession.MapToSdr(new(1, 1, true, pq), new float[4]);
        int pixel = ThumbnailPixels.Pack(result)[0];
        foreach (int shift in new[] { 0, 8, 16 })
            if (((pixel >> shift) & 255) is < 236 or > 244) throw new Exception("PQ reference white");
        Console.WriteLine("DESKTOP_SDR_OK");
    }
}

internal sealed partial class Viewer
{
    // Render copies the pixels synchronously on the dispatcher.
    private partial bool PresenterUses(float[] array) => false;

    private readonly DesktopPlane plane;
    private DesktopPlane CreatePlane() => new(this);

    // SDR compositor path. A rendered tag marks submission to Avalonia, not hardware scanout.
    private sealed partial class DesktopPlane(Viewer owner) : Control
    {
        private WriteableBitmap? bitmap;
        private DisplayProfile? transform;
        private (string? Path, DateTime Stamp, long Generation) profileKey;
        private Avalonia.Threading.DispatcherTimer? monitorTimer;

        // MonitorFromPoint takes POINT by value (two signed 32-bit coordinates).
        [LibraryImport("user32.dll")]
        private static partial nint MonitorFromPoint(long point, uint flags);

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (!DisplayPolicy.UseProfile(DisplayPolicy.Host, false, true)) return;
            monitorTimer = new() { Interval = TimeSpan.FromSeconds(1) };
            monitorTimer.Tick += RefreshProfile;
            monitorTimer.Start();
            LayoutUpdated += FirstLayout;
        }

        private void FirstLayout(object? sender, EventArgs args)
        {
            if (!IsEffectivelyVisible || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            LayoutUpdated -= FirstLayout;
            RefreshProfile(sender, args);
        }

        private bool refreshing;
        private static readonly Dictionary<PixelPoint, (long Time, Task<string?> Result)> profiles = new();
        private static readonly SemaphoreSlim probe = new(1);

        // Querying colord can start several processes. Share a single
        // pending result per screen and never block the compositor thread.
        private static Task<string?> Resolve(PixelPoint point)
        {
            long now = Environment.TickCount64;
            if (profiles.TryGetValue(point, out var cached) &&
                (!cached.Result.IsCompleted || now - cached.Time < 15000)) return cached.Result;
            if (profiles.Count >= 32) profiles.Clear();
            var result = Task.Run(async () =>
            {
                await probe.WaitAsync();
                try
                {
                    nint monitor = OperatingSystem.IsWindows()
                        ? MonitorFromPoint((long)point.Y << 32 | (uint)point.X, 2) : 0;
                    return DisplayProfile.Resolve(point.X, point.Y, monitor);
                }
                finally { probe.Release(); }
            });
            profiles[point] = (now, result);
            return result;
        }

        private PixelPoint ScreenCenter()
        {
            var center = this.PointToScreen(new Point(Bounds.Width / 2, Bounds.Height / 2));
            var bounds = TopLevel.GetTopLevel(this)?.Screens?.ScreenFromPoint(center)?.Bounds;
            return bounds is { } rect ? new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2) : center;
        }

        // A paused viewer also needs an update. Discard the result if a
        // detach, monitor move or project switch raced the background work.
        private async void RefreshProfile(object? sender, EventArgs args)
        {
            if (refreshing || !IsEffectivelyVisible || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            refreshing = true;
            DisplayProfile? replacement = null;
            try
            {
                var lifetime = monitorTimer;
                var settings = App.Defaults;
                var generation = EditorSession.ColorGeneration;
                var screen = ScreenCenter();
                bool Current() => lifetime == monitorTimer && IsEffectivelyVisible &&
                    settings == App.Defaults && generation == EditorSession.ColorGeneration && screen == ScreenCenter();
                string? path = null;
                if (DisplayPolicy.UseProfile(DisplayPolicy.Host, DisplayProfile.WindowsAcm, settings.UseDisplayProfile))
                    path = settings.DisplayProfilePath.Length == 0 ? await Resolve(screen) : settings.DisplayProfilePath;
                DateTime stamp = path == null ? default : await Task.Run(() => File.GetLastWriteTimeUtc(path));
                var key = (path, stamp, generation);
                if (profileKey == key || !Current()) return;
                if (path != null)
                {
                    try { replacement = await Task.Run(() => DisplayProfile.Open(path)); }
                    catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException)
                    { Console.Error.WriteLine(error.Message); }
                }
                if (!Current()) return;
                transform?.Dispose();
                transform = replacement;
                replacement = null;
                profileKey = key;
                current = null;
                InvalidateVisual();
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { replacement?.Dispose(); refreshing = false; }
        }
        internal int Sample()
        {
            using var data = bitmap!.Lock();
            return Marshal.ReadInt32(data.Address) & 0xffffff;
        }
        private Picture? current;
        private float[]? scratch;
        private int[] packed = [];
        internal event Action<Exception>? Failed;
        internal void RequestFrame() => InvalidateVisual();
        internal void RequestVideoFrame() => InvalidateVisual();

        public override unsafe void Render(DrawingContext context)
        {
            var picture = owner.image;
            if (picture == null) return;
            if (current != picture)
            {
                try
                {
                    var frame = picture.Frame;
                    int w = frame.Width, h = frame.Height;
                    if (bitmap?.PixelSize != new PixelSize(w, h))
                    {
                        bitmap?.Dispose();
                        bitmap = null;
                        packed = [];
                        scratch = null;
                    }
                    if (frame.IsPq) frame = EditorSession.MapToSdr(frame, scratch ??= new float[w * h * 4]);
                    bitmap ??= new WriteableBitmap(new(w, h), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    using var buffer = bitmap.Lock();
                    int stride = buffer.RowBytes;
                    nint address = buffer.Address;
                    if (!frame.Bgra.IsEmpty && stride == w * 4 && transform == null)
                    {
                        frame.Bgra.Span.CopyTo(new Span<int>((void*)address, checked(w * h)));
                    }
                    else if (stride == w * 4 && transform == null && h >= 512 && !frame.IsPq &&
                        frame.Pixels.Length == (long)w * h * 4)
                    {
                        // Disjoint row bands finish before unlocking the bitmap.
                        int bands = Math.Min(Environment.ProcessorCount, 8);
                        Parallel.For(0, bands, band =>
                        {
                            int first = h * band / bands, end = h * (band + 1) / bands;
                            int count = (end - first) * w;
                            ThumbnailPixels.PackPixels(frame.Pixels.Span.Slice(first * w * 4, count * 4),
                                new Span<int>((void*)(address + first * stride), count));
                        });
                    }
                    else
                    {
                        if (packed.Length != w * h) packed = new int[w * h];
                        void Pack()
                        {
                            if (frame.Bgra.IsEmpty) ThumbnailPixels.Pack(frame, packed);
                            else frame.Bgra.Span.CopyTo(packed);
                        }
                        Pack();
                        if (transform != null)
                        {
                            try { transform.Apply(packed); }
                            catch (InvalidOperationException error)
                            {
                                transform.Dispose();
                                transform = null;
                                Pack();
                                Console.Error.WriteLine(error.Message);
                            }
                        }
                        for (int y = 0; y < h; y++)
                            Marshal.Copy(packed, y * w, address + y * stride, w);
                    }
                    current = picture;

                }
                catch (Exception error)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (owner.image == picture) Failed?.Invoke(error);
                    });
                    return;
                }
            }
            context.DrawImage(bitmap!, new Rect(Bounds.Size));
            Volatile.Write(ref owner.shown, picture);
            // Desktop can count distinct deliveries, including when an ICC
            // refresh repaints the same picture. It has no presentation callback.
            if (Interlocked.Exchange(ref owner.presented, picture.Tag) != picture.Tag)
                Interlocked.Increment(ref owner.presentationCount);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            LayoutUpdated -= FirstLayout;
            monitorTimer?.Stop();
            monitorTimer = null;
            transform?.Dispose();
            transform = null;
            profileKey = default;
            bitmap?.Dispose();
            bitmap = null;
            current = null;
            Volatile.Write(ref owner.shown, null);
            Volatile.Write(ref owner.presented, 0);
            base.OnDetachedFromVisualTree(e);
        }
    }
}
