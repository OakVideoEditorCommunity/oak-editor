using Oak.Application;
using Quercus;

internal static class ScopeChecks
{
    /// <summary>Verify video analysis scopes against fixture data.</summary>
    public static void Run()
    {
        float[] pixels = [0, 0, 0, 1, 1, 1, 1, 1, 1, 0, 0, 1, float.NaN, 0, 1, 1];
        foreach (bool pq in new[] { false, true })
        {
            var data = new VideoScopes(new DisplayFrame(4, 1, pq, pixels));
            if (data.Histogram.Sum() != 3 || data.Histogram[0] != 1 || data.Histogram[63] != 1 ||
                data.Histogram[pq ? 16 : 13] != 1) throw new Exception("Histogram signal range");
            if (data.Waveform.Sum() != 3 || data.Waveform[127 * 256] != 1 || data.Waveform[64] != 1)
                throw new Exception("Waveform projection");
            if (data.Chroma.Sum() != 3 || data.Chroma[95 * 192 + 96] != 2 ||
                data.Chroma.Take(192).Sum() != 1) throw new Exception("Vectorscope projection");
        }
        var clipped = new VideoScopes(new(2, 1, false, new float[] { -2, -2, -2, 1, 2, 2, 2, 1 }));
        if (clipped.Histogram[0] != 1 || clipped.Histogram[63] != 1) throw new Exception("Scope clipping");
        try { _ = new VideoScopes(new(1, 1, false, new float[3])); throw new Exception("Malformed frame accepted"); }
        catch (ArgumentException) { }
        Console.WriteLine("PASS: preview histogram, waveform, vectorscope and PQ coefficients");
    }
}
