using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Oak.Application;
using Quercus;

/// <summary>One source image per visible clip head, below its label.</summary>
internal sealed class ThumbnailLayer(ProjectDocument document, ScrollViewer scroll) : Control
{
    private readonly record struct Entry(double X, double Y, double Width, VideoSource Source);
    private readonly List<Entry> clips = [];
    private readonly record struct Version(long Length, DateTime Modified);
    private readonly Dictionary<VideoSource, (Version Stamp, WriteableBitmap Image)> cache = [];

    /// <summary>Identify a thumbnail source by file size and modification time.</summary>
    private static Version? ReadVersion(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return new Version(file.Length, file.LastWriteTimeUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    private CancellationTokenSource? active;
    private bool stopped;
    internal int Generated { get; private set; }
    internal int Drawn { get; private set; }

    /// <summary>Discard entries belonging to the previous timeline.</summary>
    internal void Reset()
    {
        clips.Clear();
        Drawn = 0;
    }

    /// <summary>Register a clip for thumbnail presentation.</summary>
    internal void Add(double x, double y, double width, VideoSource source)
    {
        if (width >= 16 && source.MediaIn.Denominator > 0 && source.MediaIn.Numerator >= 0)
            clips.Add(new(x + 2, y + 27, width - 4, source));
    }

    /// <summary>Check whether the thumbnail intersects the viewport.</summary>
    private bool Visible(Entry entry) =>
        entry.X < scroll.Offset.X + scroll.Viewport.Width && entry.X + Math.Min(96, entry.Width) > scroll.Offset.X &&
        entry.Y < scroll.Offset.Y + scroll.Viewport.Height && entry.Y + 24 > scroll.Offset.Y;

    /// <summary>Schedule work for visible entries.</summary>
    internal void Refresh()
    {
        if (stopped) return;
        active?.Cancel();
        InvalidateVisual();
        var wanted = clips.Where(Visible).Select(c => c.Source).Distinct().Take(256).ToHashSet();
        foreach (var key in cache.Keys.Where(k => !wanted.Contains(k)).ToArray())
            if (cache.Remove(key, out var old)) old.Image.Dispose();
        if (wanted.Count == 0) return;
        active = new();
        _ = LoadAsync(wanted, active);
    }

    /// <summary>Decode a thumbnail without publishing obsolete results.</summary>
    private async Task LoadAsync(HashSet<VideoSource> wanted, CancellationTokenSource owner)
    {
        var token = owner.Token;
        try
        {
            // Coalesce scroll gestures before queuing work on the renderer.
            await Task.Delay(60, token);
            foreach (var source in wanted)
            {
                token.ThrowIfCancellationRequested();
                var version = await Task.Run(() => ReadVersion(source.Path), token);
                token.ThrowIfCancellationRequested();
                if (cache.TryGetValue(source, out var hit))
                {
                    if (version == hit.Stamp) continue;
                    cache.Remove(source);
                    hit.Image.Dispose();
                    InvalidateVisual();
                }
                if (!version.HasValue) continue;
                var (w, h) = ThumbnailPixels.Fit(source.Width, source.Height);
                try
                {
                    var frame = await document.ThumbnailAsync(source, w, h, token);
                    token.ThrowIfCancellationRequested();
                    var current = await Task.Run(() => ReadVersion(source.Path), token);
                    token.ThrowIfCancellationRequested();
                    if (current != version) continue;
                    cache[source] = (version.Value, Create(frame));
                    Generated++;
                    InvalidateVisual();
                }
                catch (InvalidDataException) when (!token.IsCancellationRequested)
                {
                    // Leave failures uncached so a recovered source can retry.
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
        finally
        {
            if (active == owner) active = null;
            owner.Dispose();
        }
    }

    /// <summary>Pack floating-point preview pixels into an Avalonia bitmap.</summary>
    internal static WriteableBitmap Create(DisplayFrame frame)
    {
        int[] packed = ThumbnailPixels.Pack(frame);
        var image = new WriteableBitmap(new(frame.Width, frame.Height), new(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        try
        {
            using var buffer = image.Lock();
            for (int y = 0; y < frame.Height; y++)
                Marshal.Copy(packed, y * frame.Width, buffer.Address + y * buffer.RowBytes, frame.Width);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    /// <summary>Stop accepting requests and release cached images.</summary>
    internal void Stop()
    {
        stopped = true;
        ClearImages();
    }

    /// <summary>Cancel pending loads before disposing cached bitmaps.</summary>
    internal void ClearImages()
    {
        active?.Cancel();
        Drawn = 0;
        foreach (var item in cache.Values) item.Image.Dispose();
        cache.Clear();
    }

    /// <summary>Paint available thumbnails for visible entries.</summary>
    public override void Render(DrawingContext context)
    {
        Drawn = 0;
        foreach (var entry in clips)
        {
            if (!Visible(entry) || !cache.TryGetValue(entry.Source, out var item)) continue;
            var image = item.Image;
            double scale = Math.Min(.5, entry.Width / image.PixelSize.Width);
            context.DrawImage(image, new Rect(entry.X, entry.Y, image.PixelSize.Width * scale, image.PixelSize.Height * scale));
            Drawn++;
        }
    }
}
