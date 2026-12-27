using Quercus;

namespace Oak.Application;

/// <summary>Full-range signal scopes for the unpadded display preview.
/// Values are nonlinear code values, not absolute luminance in nits.</summary>
public sealed class VideoScopes
{
    public const int Columns = 256, Levels = 128, Side = 192;
    public int[] Histogram { get; } = new int[64];
    public int[] Waveform { get; } = new int[Columns * Levels];
    public int[] Chroma { get; } = new int[Side * Side];
    public bool IsPq { get; }

    /// <summary>Clamp full-scale values to the last available signal bin.</summary>
    private static int Bin(float signal, int size) =>
        Math.Min(size - 1, (int)(Math.Clamp(signal, 0, 1) * size));

    /// <summary>Accumulate scopes from the validated display raster.</summary>
    public VideoScopes(DisplayFrame frame)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || (long)frame.Width * frame.Height != frame.Pixels.Length / 4 ||
            frame.Pixels.Length % 4 != 0)
            throw new ArgumentException("Expected packed RGBA", nameof(frame));
        IsPq = frame.IsPq;
        float kr = IsPq ? .2627f : .2126f, kb = IsPq ? .0593f : .0722f;
        ReadOnlySpan<float> rgba = frame.Pixels.Span;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            float r = rgba[i], g = rgba[i + 1], b = rgba[i + 2];
            if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b)) continue;
            float y = g + kr * (r - g) + kb * (b - g);
            if (!float.IsFinite(y)) continue;
            Histogram[Bin(y, Histogram.Length)]++;
            int column = (int)((long)(i / 4 % frame.Width) * Columns / frame.Width);
            Waveform[(Levels - 1 - Bin(y, Levels)) * Columns + column]++;
            int u = Bin(.5f + (b - y) / (2 * (1 - kb)), Side);
            int v = Bin(.5f + (r - y) / (2 * (1 - kr)), Side);
            Chroma[(Side - 1 - v) * Side + u]++;
        }
    }
}
