using Quercus;

namespace Oak.Application;

/// <summary>Display-only OpenFX controls. Treat the overlay as premultiplied sRGB
/// with a 100 nit reference white. Preserve the original preview for exit.</summary>
public static class OverlayComposite
{
    /// <summary>Combine the CPU overlay with the current display raster.</summary>
    public static DisplayFrame Apply(DisplayFrame frame, ReadOnlySpan<float> layer, int width, int height)
    {
        if (width < 1 || height < 1 || width > frame.Width || height > frame.Height ||
            (long)frame.Width * frame.Height != frame.Pixels.Length / 4 || frame.Pixels.Length % 4 != 0 ||
            (long)width * height * 4 != layer.Length)
            throw new ArgumentException("Invalid overlay shape");
        var pixels = frame.Pixels.ToArray();
        int top = (frame.Height - height) / 2, left = (frame.Width - width) / 2;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var src = layer.Slice((y * width + x) * 4, 4);
            if (!float.IsFinite(src[3]) || src[3] <= 0) continue;
            float alpha = Math.Min(1, src[3]);
            var dst = pixels.AsSpan(((y + top) * frame.Width + left + x) * 4, 4);
            float r = Linear(src[0], alpha), g = Linear(src[1], alpha), b = Linear(src[2], alpha);
            if (frame.IsPq)
            {
                // Linear sRGB D65 to Rec.2020 D65.
                (r, g, b) = (.627404f*r + .329283f*g + .043313f*b,
                    .069097f*r + .91954f*g + .011363f*b, .016391f*r + .088013f*g + .895596f*b);
            }
            dst[0] = Over(r, dst[0], alpha, frame.IsPq);
            dst[1] = Over(g, dst[1], alpha, frame.IsPq);
            dst[2] = Over(b, dst[2], alpha, frame.IsPq);
            dst[3] = alpha + dst[3] * (1 - alpha);
        }
        return frame with { Pixels = pixels };
    }

    /// <summary>Undo premultiplication before transfer conversion.</summary>
    private static float Linear(float value, float alpha)
    {
        float v = float.IsFinite(value) ? Math.Clamp(value / alpha, 0, 1) : 0;
        return v <= .04045f ? v / 12.92f : MathF.Pow((v + .055f) / 1.055f, 2.4f);
    }

    /// <summary>Blend a channel using the SDR or PQ path.</summary>
    private static float Over(float source, float target, float alpha, bool pq)
    {
        if (!pq)
        {
            float v = source * alpha + Linear(target, 1) * (1 - alpha);
            return v <= .0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - .055f;
        }
        // ST 2084 uses 10000 nit units.
        const double m1 = 2610d / 16384, m2 = 2523d / 32, c1 = 3424d / 4096,
            c2 = 2413d / 128, c3 = 2392d / 128;
        double vPq = source * alpha * .01;
        if (alpha < 1 && float.IsFinite(target))
        {
            double t = Math.Pow(Math.Clamp(target, 0, 1), 1 / m2);
            vPq += (1 - alpha) * Math.Pow(Math.Max(t - c1, 0) / (c2 - c3 * t), 1 / m1);
        }
        double p = Math.Pow(vPq, m1);
        return (float)Math.Pow((c1 + c2 * p) / (1 + c3 * p), m2);
    }
}
