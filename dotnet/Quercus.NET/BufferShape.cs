namespace Quercus;

/// <summary>Validate native descriptors before copying or exposing any bytes.</summary>
internal static class BufferShape
{
    internal static void Audio(AudioBlockInfo info, int frames)
    {
        if (frames <= 0 || info.sample_rate != 48000 || info.channel_count != 2 ||
            info.channel_layout != 3 || info.sample_count != checked((nuint)frames * 2))
            throw new InvalidDataException("Unexpected audio block shape");
    }

    internal static nuint Camera(VideoFrameInfo info, int width, int height)
    {
        if (width <= 0 || height <= 0 || info.width != width || info.height != height ||
            info.pixel_format != 0 || info.linesize != checked(width * 16) ||
            info.byte_count != checked((nuint)info.linesize * (nuint)height))
            throw new InvalidDataException($"Expected packed RGBA F32 {width}x{height}, received {info.width}x{info.height}, format={info.pixel_format}, stride={info.linesize}, bytes={info.byte_count}");
        return info.byte_count;
    }

    // Fill backwards so the unread source remains in the prefix of the same
    // playback buffer. Reuse duplicate scanlines at common integer zooms.
    internal static void ExpandProxy(float[] pixels, int w, int h, int width, int height)
    {
        if (w <= 0 || h <= 0 || w > width || h > height || pixels.LongLength != checked((long)width * height * 4))
            throw new ArgumentException("Invalid proxy dimensions");
        var rgba = System.Runtime.InteropServices.MemoryMarshal.Cast<float, System.Numerics.Vector4>(pixels.AsSpan());
        int previous = -1;
        for (int y = height - 1; y >= 0; --y)
        {
            int row = (int)((long)y * h / height);
            var output = rgba.Slice(y * width, width);
            if (row == previous) rgba.Slice((y + 1) * width, width).CopyTo(output);
            else
                for (int x = width - 1; x >= 0; --x)
                    output[x] = rgba[row * w + (int)((long)x * w / width)];
            previous = row;
        }
    }

    internal static void Decoded(int width, int height, int strideBytes, nuint allocation)
    {
        if (width <= 0 || height <= 0 || strideBytes < checked(width * 16) ||
            strideBytes % sizeof(float) != 0 || allocation < (nuint)checked(strideBytes * height))
            throw new InvalidDataException("Inconsistent frame geometry");
    }
}
