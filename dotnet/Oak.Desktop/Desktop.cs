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
    public static bool SdrOnly => true;
    /// <summary>Configure platform detection and text shaping after installing the Windows system SQLite
    /// resolver.</summary>
    public AppBuilder Configure(AppBuilder builder)
    {
        if (OperatingSystem.IsWindows())
            NativeLibrary.SetDllImportResolver(typeof(LibrarySnapshot).Assembly,
                (name, assembly, _) => name == "sqlite3"
                    ? NativeLibrary.Load("winsqlite3.dll", assembly, DllImportSearchPath.System32) : 0);
        EditorSession.ResetColorConfig();
        return builder.UsePlatformDetect().UseHarfBuzz();
    }
    /// <summary>Desktop presentation has no separate display service to stop.</summary>
    public void Stop() { }

    /// <summary>Check that PQ reference white survives SDR conversion and eight-bit packing.</summary>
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
    private readonly DesktopPlane plane;
    /// <summary>Bind the desktop drawing control to this viewer.</summary>
    private DesktopPlane CreatePlane() => new(this);

    // SDR compositor path. A rendered tag marks submission to Avalonia, not hardware scanout.
    private sealed partial class DesktopPlane(Viewer owner) : Control
    {
        private WriteableBitmap? bitmap;
        private DisplayProfile? transform;
        private (string? Path, DateTime Stamp, long Generation) profileKey;
        private Avalonia.Threading.DispatcherTimer? monitorTimer;

        // MonitorFromPoint takes POINT by value (two signed 32-bit coordinates).
        /// <summary>Locate the monitor containing a packed signed screen point.</summary>
        [LibraryImport("user32.dll")]
        private static partial nint MonitorFromPoint(long point, uint flags);

        /// <summary>Watch display changes only when the desktop policy enables profile
        /// conversion.</summary>
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (!DisplayPolicy.UseProfile(DisplayPolicy.Host, false, true)) return;
            monitorTimer = new() { Interval = TimeSpan.FromSeconds(1) };
            monitorTimer.Tick += RefreshProfile;
            monitorTimer.Start();
            LayoutUpdated += FirstLayout;
        }

        /// <summary>Wait for visible geometry before resolving the first monitor.</summary>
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
        /// <summary>Resolve the monitor profile asynchronously and reuse recent lookup results.</summary>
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

        /// <summary>Use the center of the viewer to choose a monitor when the window spans
        /// screens.</summary>
        private PixelPoint ScreenCenter()
        {
            var center = this.PointToScreen(new Point(Bounds.Width / 2, Bounds.Height / 2));
            var bounds = TopLevel.GetTopLevel(this)?.Screens?.ScreenFromPoint(center)?.Bounds;
            return bounds is { } rect ? new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2) : center;
        }

        // A paused viewer also needs an update. Discard the result if a
        // detach, monitor move or project switch raced the background work.
        /// <summary>Discard stale profile lookups if the viewer moves or its display settings
        /// change.</summary>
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
                // Check that the asynchronous lookup still belongs to the attached viewer and current
                // settings.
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
        /// <summary>Read the first packed pixel while holding the bitmap lock for the surface smoke
        /// check.</summary>
        internal int Sample()
        {
            using var data = bitmap!.Lock();
            return Marshal.ReadInt32(data.Address) & 0xffffff;
        }
        private Picture? current;
        private float[]? scratch;
        private int[] packed = [];
        internal event Action<Exception>? Failed;
        /// <summary>Invalidate the desktop control for a changed picture.</summary>
        internal void RequestFrame() => InvalidateVisual();
        /// <summary>Request another Avalonia draw for presentation tracking.</summary>
        internal void RequestVideoFrame() => InvalidateVisual();

        /// <summary>Map the current picture into the desktop bitmap and report submission to
        /// Avalonia.</summary>
        public override void Render(DrawingContext context)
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
                        packed = new int[w * h];
                        scratch = null;
                    }
                    if (frame.IsPq) frame = EditorSession.MapToSdr(frame, scratch ??= new float[w * h * 4]);
                    ThumbnailPixels.Pack(frame, packed);
                    if (transform != null)
                    {
                        try { transform.Apply(packed); }
                        catch (InvalidOperationException error)
                        {
                            transform.Dispose();
                            transform = null;
                            ThumbnailPixels.Pack(frame, packed);
                            Console.Error.WriteLine(error.Message);
                        }
                    }
                    bitmap ??= new WriteableBitmap(new(w, h), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    using var buffer = bitmap.Lock();
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(packed, y * w, buffer.Address + y * buffer.RowBytes, w);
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
            Volatile.Write(ref owner.presented, picture.Tag);
        }

        /// <summary>Detach layout and monitor callbacks before releasing display resources.</summary>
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
