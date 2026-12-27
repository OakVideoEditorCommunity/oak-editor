namespace Quercus;

/// <summary>Validate native descriptors before copying or exposing any bytes.</summary>
internal static class BufferShape
{
    /// <summary>Check sample format and frame count before accessing a native audio block.</summary>
    internal static void Audio(AudioBlockInfo info, int frames)
    {
        if (frames <= 0 || info.sample_rate != 48000 || info.channel_count != 2 ||
            info.channel_layout != 3 || info.sample_count != checked((nuint)frames * 2))
            throw new InvalidDataException("Unexpected audio block shape");
    }

    /// <summary>Validate camera raster storage against the requested dimensions.</summary>
    internal static nuint Camera(VideoFrameInfo info, int width, int height)
    {
        if (width <= 0 || height <= 0 || info.width != width || info.height != height ||
            info.pixel_format != 0 || info.linesize != checked(width * 16) ||
            info.byte_count != checked((nuint)info.linesize * (nuint)height))
            throw new InvalidDataException("Expected packed RGBA F32 camera frame");
        return info.byte_count;
    }

    /// <summary>Ensure the final decoded row fits the allocation even with row padding.</summary>
    internal static void Decoded(int width, int height, int strideBytes, nuint allocation)
    {
        if (width <= 0 || height <= 0 || strideBytes < checked(width * 16) ||
            strideBytes % sizeof(float) != 0 || allocation < (nuint)checked(strideBytes * height))
            throw new InvalidDataException("Inconsistent frame geometry");
    }
}
