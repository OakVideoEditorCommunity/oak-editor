using Quercus;

namespace Oak.Application;

public static class ThumbnailPixels
{
    // Render at 2x density and fit the clip's lower strip without stretching.
    /// <summary>Preserve aspect ratio within thumbnail bounds.</summary>
    public static (int Width, int Height) Fit(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        double scale = Math.Min(192d / width, 48d / height);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Allocate packed pixels for an SDR thumbnail.</summary>
    public static int[] Pack(DisplayFrame frame)
    {
        var pixels = frame.Pixels.Span;
        if (frame.IsPq || frame.Width <= 0 || frame.Height <= 0 ||
            (long)frame.Width * frame.Height * 4 != pixels.Length)
            throw new InvalidDataException("Invalid SDR thumbnail");
        var packed = new int[pixels.Length / 4];
        Pack(frame, packed);
        return packed;
    }

    /// <summary>Pack SDR pixels into caller-provided storage.</summary>
    public static void Pack(DisplayFrame frame, Span<int> packed)
    {
        var pixels = frame.Pixels.Span;
        if (frame.IsPq || frame.Width <= 0 || frame.Height <= 0 ||
            (long)frame.Width * frame.Height != packed.Length || pixels.Length != (long)packed.Length * 4)
            throw new InvalidDataException("Invalid SDR buffer");
        // Quantize finite channels to eight bits and replace invalid values with zero.
        static int Code(float value) => float.IsFinite(value) ? (int)Math.Round(255 * Math.Clamp(value, 0, 1)) : 0;
        for (int i = 0; i < packed.Length; i++)
        {
            int p = 4 * i;
            packed[i] = unchecked((int)0xff000000) | Code(pixels[p]) << 16 | Code(pixels[p + 1]) << 8 | Code(pixels[p + 2]);
        }
    }
}
