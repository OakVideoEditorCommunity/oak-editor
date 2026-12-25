using Quercus;

namespace Oak.Application;

/// <summary>Exact preview dimensions and the fixed 16:9 multicam raster.</summary>
public static class PreviewSurface
{
    public const int Width = 640, Height = 360, MaxDimension = 7680;

    // Slow effects can finish several ticks late. Let demand rendering
    // catch up before taking the project lock for a speculative frame.
    public static bool CanPrefetchAfter(long tail, long clock, long last) =>
        tail >= clock && tail < last;

    // Bound outstanding RGBA32F previews by both count and display pixels.
    // One frame is still needed when a single raster exceeds the budget.
    public static int PrefetchDepth(int width, int height)
    {
        Dimensions(width, height, nameof(width));
        return (int)Math.Clamp((1350L << 20) / (16L * width * height), 1, 10);
    }

    // The FHD envelope rotates with portrait footage. No window, playback
    // state or timing signal participates in choosing the render dimensions.
    public static int DefaultDivisor(int width, int height, bool proxy) =>
        !proxy && (Math.Max(width, height) > 1920 || Math.Min(width, height) > 1080) ? 2 : 1;

    public static (int Width, int Height) Size(int sourceWidth, int sourceHeight, int divisor = 1)
    {
        Dimensions(sourceWidth, sourceHeight, nameof(sourceWidth));
        if (divisor is not (1 or 2 or 4)) throw new ArgumentOutOfRangeException(nameof(divisor));
        return ((sourceWidth + divisor - 1) / divisor, (sourceHeight + divisor - 1) / divisor);
    }

    public static (double Width, double Height) LogicalSize(int sourceWidth, int sourceHeight, double scaling)
    {
        Dimensions(sourceWidth, sourceHeight, nameof(sourceWidth));
        if (!double.IsFinite(scaling) || scaling <= 0) throw new ArgumentOutOfRangeException(nameof(scaling));
        return (sourceWidth / scaling, sourceHeight / scaling);
    }

    public static DisplayFrame Exact(DisplayFrame frame, int width, int height)
    {
        Dimensions(width, height, nameof(width));
        if (frame.Width != width || frame.Height != height || frame.Pixels.Length != width * height * 4)
            throw new ArgumentException("Invalid preview frame layout", nameof(frame));
        return frame;
    }

    public static DisplayFrame Center(DisplayFrame frame, int canvasWidth = Width, int canvasHeight = Height)
    {
        Dimensions(canvasWidth, canvasHeight, nameof(canvasWidth));
        int w = frame.Width, h = frame.Height;
        if (w < 1 || w > canvasWidth || h < 1 || h > canvasHeight || frame.Pixels.Length != w * h * 4)
            throw new ArgumentException("Invalid preview frame layout", nameof(frame));
        if (w == canvasWidth && h == canvasHeight) return frame;

        var padded = new float[canvasWidth * canvasHeight * 4];
        int start = ((canvasHeight - h) / 2 * canvasWidth + (canvasWidth - w) / 2) * 4;
        for (int y = 0; y < h; y++)
            frame.Pixels.Span.Slice(y * w * 4, w * 4).CopyTo(padded.AsSpan(start + y * canvasWidth * 4));
        return new(canvasWidth, canvasHeight, frame.IsPq, padded);
    }

    private static void Dimensions(int width, int height, string parameter)
    {
        if (width is < 1 || height is < 1 || width > MaxDimension || height > MaxDimension)
            throw new ArgumentOutOfRangeException(parameter);
    }
}
