using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Oak.Application;
using Quercus;

internal sealed class ScopeView : DockPanel
{
    private readonly TextBlock signal = new() { Foreground = Brushes.Silver, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Image plot = new() { Stretch = Stretch.Uniform };
    private WriteableBitmap? bitmap;
    internal int Samples { get; private set; }

    /// <summary>Prepare the video scope display.</summary>
    public ScopeView()
    {
        SetDock(signal, Dock.Bottom);
        Children.Add(signal);
        Children.Add(plot);
        IsVisible = false;
    }

    /// <summary>Clear scope data when the source changes.</summary>
    public void Reset()
    {
        plot.Source = null;
        bitmap?.Dispose();
        bitmap = null;
        Samples = 0;
        signal.Text = "";
    }

    /// <summary>Check visibility of sparse histogram bins.</summary>
    internal void VerifySparseHistogram()
    {
        float[] rgba = new float[1024 * 4];
        rgba[^4] = rgba[^3] = rgba[^2] = 1;
        Show(new VideoScopes(new DisplayFrame(1024, 1, false, rgba)), 1);
        using (var buffer = bitmap!.Lock())
        {
            int row = buffer.RowBytes * 127;
            int green = Marshal.ReadByte(buffer.Address, row + 255 * 4 + 1);
            int empty = Marshal.ReadByte(buffer.Address, row + 128 * 4 + 1);
            if (green < 110 || empty >= 110) throw new Exception("Sparse histogram rendering");
        }
        Reset();
    }

    /// <summary>Choose the raster and counts for the requested scope.</summary>
    internal void Show(VideoScopes data, int mode)
    {
        var (width, height, counts) = mode switch
        {
            1 => (256, 128, data.Histogram),
            2 => (VideoScopes.Columns, VideoScopes.Levels, data.Waveform),
            3 => (VideoScopes.Side, VideoScopes.Side, data.Chroma),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        Samples = counts.Sum();
        signal.Text = data.IsPq ? "BT.2020 PQ   ·   0–1023" : "sRGB   ·   0–100%";
        int peak = Math.Max(1, counts.Max());
        var pixels = new int[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = y * width + x;
            // Round up so even a single clipped pixel remains visible.
            int count = mode == 1
                ? ((long)counts[x / 4] * height > (height - y - 1) * (long)peak ? peak : 0)
                : counts[index];
            bool grid = mode == 3 ? x == width / 2 || y == height / 2 : y % (height / 4) == 0;
            int green = count == 0 ? (grid ? 55 : 16) : 110 + (int)(145 * Math.Sqrt((double)count / peak));
            pixels[index] = unchecked((int)0xff000000) | (green * 2 / 3 << 16) | (green << 8) | green * 4 / 5;
        }
        if (bitmap == null || bitmap.PixelSize != new PixelSize(width, height))
        {
            plot.Source = null;
            bitmap?.Dispose();
            bitmap = new(new(width, height), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        using (var buffer = bitmap.Lock())
            for (int y = 0; y < height; y++)
                Marshal.Copy(pixels, y * width, buffer.Address + y * buffer.RowBytes, width);
        plot.Source = bitmap;
        plot.InvalidateVisual();
    }
}
