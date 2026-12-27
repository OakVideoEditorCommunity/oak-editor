using Quercus;

internal static unsafe partial class Program
{
    // Use only the first decoded row to limit the luminance of the displayed test.
    /// <summary>Decode a file through Quercus and compare its ramp with the display fixture.</summary>
    static void DecodeRamp(string filename)
    {
        using var decoder = new VideoDecoder(filename);
        using var frame = decoder.DecodeRgbaFloat(new Rational(0, 1));
        if (frame.Width != 1024 || frame.Height != 32)
            throw new InvalidDataException("Expected 1024x32 F32 RGBA");
        frame.ReadPixels((data, stride) =>
        {
            var codes = new uint[1024];
            for (int x = 0; x < 1024; ++x)
            {
                Near(data[4 * x + 3], 1);
                for (int c = 0; c < 3; ++c)
                {
                    float v = data[4 * x + c];
                    Near(v, x / 1023f, .499f / 1023);
                    codes[x] |= (uint)Math.Round(v * 1023) << (20 - c * 10);
                }
            }
            WriteFrame("pq", codes);
        });
    }
}
