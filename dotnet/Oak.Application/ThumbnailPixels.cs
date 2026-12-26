using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;
using Quercus;

namespace Oak.Application;

public static class ThumbnailPixels
{
    // Render at 2x density and fit the clip's lower strip without stretching.
    public static (int Width, int Height) Fit(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        double scale = Math.Min(192d / width, 48d / height);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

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

    public static void Pack(DisplayFrame frame, Span<int> packed)
    {
        var pixels = frame.Pixels.Span;
        if (frame.IsPq || frame.Width <= 0 || frame.Height <= 0 ||
            (long)frame.Width * frame.Height != packed.Length || pixels.Length != (long)packed.Length * 4)
            throw new InvalidDataException("Invalid SDR buffer");
        PackPixels(pixels, packed);
    }

    public static void PackPixels(ReadOnlySpan<float> pixels, Span<int> packed)
    {
        if (pixels.Length != 4L * packed.Length) throw new InvalidDataException("Invalid SDR buffer");
        int i = 0;
        if (Vector256.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            // RGBA floats to opaque BGRA bytes. Match the scalar path for
            // non-finite samples and midpoint rounding.
            static Vector256<int> Convert(Vector256<float> v)
            {
                v = Vector256.IsFinite(v) & v;
                v = Vector256.Min(Vector256.Max(v, Vector256<float>.Zero), Vector256<float>.One);
                return Vector256.ConvertToInt32(Vector256.Round(v * 255f));
            }
            var order = Vector256.Create(
                (byte)2,1,0,3, 6,5,4,7, 10,9,8,11, 14,13,12,15,
                18,17,16,19, 22,21,20,23, 26,25,24,27, 30,29,28,31);
            ref float src = ref MemoryMarshal.GetReference(pixels);
            ref int dst = ref MemoryMarshal.GetReference(packed);
            for (; i <= packed.Length - 8; i += 8)
            {
                nuint start = (nuint)i * 4;
                var a = Convert(Vector256.LoadUnsafe(ref src, start));
                var b = Convert(Vector256.LoadUnsafe(ref src, start + 8));
                var c = Convert(Vector256.LoadUnsafe(ref src, start + 16));
                var d = Convert(Vector256.LoadUnsafe(ref src, start + 24));
                var bytes = Vector256.Narrow(Vector256.Narrow(a, b), Vector256.Narrow(c, d)).AsByte();
                var bgra = Vector256.Shuffle(bytes, order).AsInt32() | Vector256.Create(unchecked((int)0xff000000));
                bgra.StoreUnsafe(ref dst, (nuint)i);
            }
        }
        static int Code(float value) => float.IsFinite(value) ? (int)Math.Round(255 * Math.Clamp(value, 0, 1)) : 0;
        for (; i < packed.Length; i++)
        {
            int p = 4 * i;
            packed[i] = unchecked((int)0xff000000) | Code(pixels[p]) << 16 | Code(pixels[p + 1]) << 8 | Code(pixels[p + 2]);
        }
    }
}
