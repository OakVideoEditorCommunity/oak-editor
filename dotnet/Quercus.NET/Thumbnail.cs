namespace Quercus;

public readonly record struct VideoSource(ulong Footage, string Path, Rational MediaIn, int Width, int Height);

public sealed unsafe partial class EditorSession
{
    /// <summary>Source thumbnail in the SDR UI colour space, independent of the HDR monitor view.</summary>
    public Task<DisplayFrame> ThumbnailAsync(ulong footage, Rational time, int width, int height,
        CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 512);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, 512);
        return RenderAsync(footage, null, time, width, height, cancel, thumbnail: true);
    }

    /// <summary>Reuse SDR input and use caller storage for PQ conversion.</summary>
    public static DisplayFrame MapToSdr(DisplayFrame frame, Memory<float> scratch)
    {
        if (!frame.IsPq) return frame;
        if (frame.Width <= 0 || frame.Height <= 0 || (long)frame.Width * frame.Height * 4 != frame.Pixels.Length)
            throw new InvalidDataException("Invalid HDR frame");
        var pixels = scratch[..frame.Pixels.Length];
        frame.Pixels.CopyTo(pixels);
        MapThumbnail(pixels.Span);
        return new(frame.Width, frame.Height, false, pixels);
    }

    /// <summary>Convert the preview signal in place for an SDR thumbnail.</summary>
    private static void MapThumbnail(Span<float> pixels)
    {
        fixed (float* data = pixels)
        fixed (byte* gamut = "bt2020"u8, curve = "pq"u8)
            if (Native.core_colormath_output_spec_to_xyz_d65(data, (nuint)pixels.Length, gamut, 6, curve, 2) == 0)
                throw new InvalidDataException("Thumbnail transform failed");

        // D65 XYZ to linear sRGB. Preserve midtones, compress highlights
        // above 75% of reference white, and leave alpha untouched.
        // Encode linear intensity for SDR display.
        static float Encode(float linear)
        {
            float v = Math.Clamp(linear, 0, 1);
            return v <= .0031308f ? 12.92f * v : 1.055f * MathF.Pow(v, 1 / 2.4f) - .055f;
        }
        for (int i = 0; i < pixels.Length; i += 4)
        {
            const float gain = 10000f / 203;
            float x = pixels[i] * gain, y = pixels[i + 1] * gain, z = pixels[i + 2] * gain;
            float scale = y <= .75f ? 1 : (1 - .25f / (1 + 4 * (y - .75f))) / y;
            pixels[i] = Encode(scale * (3.24097f * x - 1.53738f * y - .49861f * z));
            pixels[i + 1] = Encode(scale * (-.96924f * x + 1.87597f * y + .04156f * z));
            pixels[i + 2] = Encode(scale * (.05563f * x - .20398f * y + 1.05697f * z));
        }
    }
}
