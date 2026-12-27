using Quercus;

namespace Oak.Application;

/// <summary>One 10-bit output surface for all angles. The cells are letterboxed
/// at preview resolution, so hit testing and the border use the same grid.</summary>
public sealed class CameraGrid
{
    public const int Width = PreviewSurface.Width, Height = PreviewSurface.Height;
    private readonly int columns, rows, count;
    public int FrameWidth { get; }
    public int FrameHeight { get; }

    /// <summary>Validate the mosaic and store the raster dimensions used for each angle.</summary>
    public CameraGrid(int rows, int columns, int count, int width, int height)
    {
        if (rows < 1 || rows > Height / 4 || columns < 1 || columns > Width / 4 ||
            count < 1 || count > rows * columns || width < 1 || height < 1)
            throw new ArgumentException("Invalid camera geometry");
        this.rows = rows;
        this.columns = columns;
        this.count = count;
        double scale = Math.Min((double)(Width / columns) / width, (double)(Height / rows) / height);
        FrameWidth = Math.Max(1, (int)Math.Round(width * scale));
        FrameHeight = Math.Max(1, (int)Math.Round(height * scale));
    }

    /// <summary>Map a point in the composite raster to an angle, returning −1 for unused cells or points
    /// outside.</summary>
    public int Hit(double x, double y)
    {
        if (!(x >= 0 && x < Width && y >= 0 && y < Height)) return -1;
        int col = (((int)x + 1) * columns - 1) / Width;
        int row = (((int)y + 1) * rows - 1) / Height;
        int index = row * columns + col;
        return index < count ? index : -1;
    }

    /// <summary>Pack the camera previews into one display frame and mark the active cell.</summary>
    public DisplayFrame Compose(IReadOnlyList<DisplayFrame> images, int active)
    {
        if (images.Count != count || (uint)active >= count) throw new ArgumentException("Missing angle");
        bool pq = images[0].IsPq;
        float[] data = new float[Width * Height * 4];
        for (int i = 0; i < count; i++)
        {
            var frame = images[i];
            if (frame.Width != FrameWidth || frame.Height != FrameHeight || frame.IsPq != pq ||
                frame.Pixels.Length != frame.Width * frame.Height * 4)
                throw new ArgumentException("Inconsistent angle frame");
            int col = i % columns, row = i / columns;
            int left = col * Width / columns, right = (col + 1) * Width / columns;
            int top = row * Height / rows, bottom = (row + 1) * Height / rows;
            int x = left + (right - left - FrameWidth) / 2, y = top + (bottom - top - FrameHeight) / 2;
            for (int line = 0; line < FrameHeight; line++)
                frame.Pixels.Span.Slice(line * FrameWidth * 4, FrameWidth * 4)
                    .CopyTo(data.AsSpan(((y + line) * Width + x) * 4));
            if (i != active) continue;
            // Limit the UI outline to reference white on the PQ surface.
            float value = pq ? .508f : 1f;
            for (int v = top; v < bottom; v++)
            for (int u = left; u < right; u++)
            {
                if (v >= top + 2 && v < bottom - 2 && u >= left + 2 && u < right - 2) continue;
                int p = (v * Width + u) * 4;
                data[p] = data[p + 1] = value;
                data[p + 2] = 0;
                data[p + 3] = 1;
            }
        }
        return new(Width, Height, pq, data);
    }
}
