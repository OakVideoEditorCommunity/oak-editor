using Quercus;

namespace Oak.Application;

public static class EyedropperColorMath
{
    /// <summary>Map a viewer point into a raster pixel and reject positions outside the displayed
    /// image.</summary>
    public static bool TryPixel(double x, double y, double width, double height,
        int pixelWidth, int pixelHeight, out int column, out int row)
    {
        column = row = 0;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) ||
            !double.IsFinite(height) || width <= 0 || height <= 0 ||
            pixelWidth <= 0 || pixelHeight <= 0 || x < 0 || y < 0 || x >= width || y >= height)
            return false;
        column = Math.Min(pixelWidth - 1, (int)(x / width * pixelWidth));
        row = Math.Min(pixelHeight - 1, (int)(y / height * pixelHeight));
        return true;
    }

    /// <summary>Interpret the selected display pixel according to its transfer function before returning a
    /// working color.</summary>
    public static RgbaColor ColorAt(DisplayFrame frame, int column, int row)
    {
        if (column < 0 || row < 0 || column >= frame.Width || row >= frame.Height ||
            frame.Pixels.Length % 4 != 0 || (long)frame.Width * frame.Height != frame.Pixels.Length / 4)
            throw new ArgumentOutOfRangeException(column < 0 || column >= frame.Width ? nameof(column) : nameof(row));
        int offset = checked((row * frame.Width + column) * 4);
        var pixel = frame.Pixels.Span.Slice(offset, 4);
        return frame.IsPq
            ? PqBt2020ToAcesCg(pixel[0], pixel[1], pixel[2], pixel[3])
            : SdrSrgbToAcesCg(pixel[0], pixel[1], pixel[2], pixel[3]);
    }

    /// <summary>Convert working-space samples for byte-based caption and shape colors.</summary>
    public static RgbaColor ToSrgb(RgbaColor c)
    {
        static double Encode(double linear) => Signal(linear <= .0031308 ? 12.92*linear : 1.055*Math.Pow(linear,1/2.4)-.055);
        return new(Encode(1.705051*c.R-.621792*c.G-.083259*c.B),
            Encode(-.130257*c.R+1.140805*c.G-.010548*c.B),
            Encode(-.024003*c.R-.128969*c.G+1.152972*c.B), Signal(c.A));
    }

    /// <summary>Decode SDR sRGB before converting the sample to the ACEScg working space.</summary>
    public static RgbaColor SdrSrgbToAcesCg(double r, double g, double b, double a = 1)
    {
        double red = SrgbLinear(r), green = SrgbLinear(g), blue = SrgbLinear(b);
        double x = .4123907992659595 * red + .357584339383878 * green + .1804807884018343 * blue;
        double y = .2126390058715104 * red + .715168678767756 * green + .0721923153607337 * blue;
        double z = .01933081871559185 * red + .11919477979462599 * green + .9505321522496606 * blue;
        return XyzD65ToAcesCg(x, y, z, a);
    }

    /// <summary>Decode PQ and transform the BT.2020 primaries before returning an ACEScg sample.</summary>
    public static RgbaColor PqBt2020ToAcesCg(double r, double g, double b, double a = 1)
    {
        // Match the preview compositor's reference: ACEScg 1.0 is 203 nits,
        // while the ST 2084 EOTF returns 1.0 at its 10,000 nit maximum.
        const double scale = 10000d / 203; // Quercus eval::PREVIEW_WHITE
        double red = scale * PqLinear(r), green = scale * PqLinear(g), blue = scale * PqLinear(b);
        double x = .6369580483012914 * red + .14461690358620832 * green + .16888097516417205 * blue;
        double y = .2627002120112671 * red + .6779980715188708 * green + .05930171646986196 * blue;
        double z = .028072693049087428 * green + 1.060985057710791 * blue;
        return XyzD65ToAcesCg(x, y, z, a);
    }

    /// <summary>Convert D65 tristimulus values to the editor’s ACEScg primaries.</summary>
    private static RgbaColor XyzD65ToAcesCg(double x, double y, double z, double a)
    {
        // Combined inverse AP1 primary matrix and Bradford D65 → ACES
        // adaptation, using quercus-core colormath's exact xy white points.
        return new(
            1.660585326491183 * x - .3152955608258707 * y - .24150932760837684 * z,
            -.6599260632241541 * x + 1.608391469566054 * y + .01729859470544546 * z,
            .009002569137834152 * x - .00356687639033731 * y + .9136433127631041 * z, a);
    }

    /// <summary>Apply the piecewise inverse sRGB transfer function.</summary>
    private static double SrgbLinear(double value)
    {
        double signal = Signal(value);
        return signal <= .04045 ? signal / 12.92 : Math.Pow((signal + .055) / 1.055, 2.4);
    }

    /// <summary>Recover linear light from a normalized PQ code value.</summary>
    private static double PqLinear(double value)
    {
        const double m1 = 2610d / 16384, m2 = 2523d / 32, c1 = 3424d / 4096,
            c2 = 2413d / 128, c3 = 2392d / 128;
        double power = Math.Pow(Signal(value), 1 / m2);
        return Math.Pow(Math.Max(power - c1, 0) / (c2 - c3 * power), 1 / m1);
    }

    /// <summary>Keep invalid display samples outside nonlinear transfer calculations.</summary>
    private static double Signal(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
}
