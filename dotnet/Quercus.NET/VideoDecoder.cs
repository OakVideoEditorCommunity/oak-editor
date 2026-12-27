using System.Buffers;
using Microsoft.Win32.SafeHandles;
using System.Text;

namespace Quercus;

internal sealed class DecoderHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Adopt the decoder pointer returned by Quercus.</summary>
    internal DecoderHandle(nint address) : base(true) => SetHandle(address);
    /// <summary>Close the native decoder once.</summary>
    protected override bool ReleaseHandle()
    {
        Native.codec_decoder_release(handle);
        return true;
    }
}

internal sealed class OptionsHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Own the frame retrieval options independently of the decoder.</summary>
    internal OptionsHandle(nint address) : base(true) => SetHandle(address);
    /// <summary>Release the native retrieval parameters.</summary>
    protected override bool ReleaseHandle()
    {
        Native.codec_retrieve_params_release(handle);
        return true;
    }
}

internal sealed class FrameHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Take ownership of a decoded frame reference.</summary>
    internal FrameHandle(nint address) : base(true) => SetHandle(address);
    /// <summary>Return the frame to the native codec.</summary>
    protected override bool ReleaseHandle()
    {
        Native.codec_frame_release(handle);
        return true;
    }
}

/// <summary>Serialized CPU decoding through the public Quercus codec API.</summary>
public sealed unsafe class VideoDecoder : IDisposable
{
    private readonly DecoderHandle decoder;
    private readonly OptionsHandle options;
    private readonly object gate = new();

    /// <summary>Open the selected stream and prepare reusable retrieval options.</summary>
    public VideoDecoder(string path, int streamIndex = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(streamIndex);
        var bytes = new UTF8Encoding(false, true).GetBytes(Path.GetFullPath(path));
        fixed (byte* id = "ffmpeg"u8, file = bytes)
        {
            decoder = new(Native.codec_decoder_open(id, 6, file, (nuint)bytes.Length, streamIndex));
            options = new(Native.codec_retrieve_params_new());
            if (decoder.IsInvalid || options.IsInvalid ||
                Native.codec_retrieve_params_set_stream(options, file, (nuint)bytes.Length, streamIndex) == 0)
            {
                Dispose();
                throw new InvalidDataException($"Cannot open video stream {streamIndex}");
            }
        }
    }

    /// <summary>Serialize decoder access and return an independently owned floating-point frame.</summary>
    public VideoFrame DecodeRgbaFloat(Rational time)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(decoder.IsClosed, this);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(time.Denominator);
            Native.codec_retrieve_params_set_time(options, time);
            return new VideoFrame(Native.codec_decoder_retrieve_video_frame(decoder, options));
        }
    }

    /// <summary>Release retrieval options and decoder under the decode lock.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            options.Dispose();
            decoder.Dispose();
        }
    }
}

/// <summary>An independently owned RGBA F32 frame. Stride includes row padding.</summary>
public sealed unsafe class VideoFrame : IDisposable
{
    private readonly FrameHandle frame;
    private readonly byte* data;
    public int Width { get; }
    public int Height { get; }
    public int StrideBytes { get; }

    /// <summary>Validate the decoded frame layout before exposing any pixels.</summary>
    internal VideoFrame(nint address)
    {
        frame = new(address);
        try
        {
            const int f32 = 4;
            if (frame.IsInvalid || Native.codec_frame_format(frame) != f32 ||
                Native.codec_frame_channel_count(frame) != 4)
                throw new InvalidDataException("Expected RGBA F32 frame");
            Width = Native.codec_frame_width(frame);
            Height = Native.codec_frame_height(frame);
            StrideBytes = Native.codec_frame_linesize_bytes(frame);
            BufferShape.Decoded(Width, Height, StrideBytes, Native.codec_frame_allocated_size(frame));
            data = Native.codec_frame_data(frame);
            if (data == null) throw new InvalidDataException("Missing CPU pixels");
        }
        catch { frame.Dispose(); throw; }
    }

    /// <summary>Borrow pixel storage only for the duration of the callback and supply the row
    /// stride.</summary>
    public void ReadPixels(ReadOnlySpanAction<float, int> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        bool added = false;
        try
        {
            frame.DangerousAddRef(ref added);
            read(new ReadOnlySpan<float>(data, StrideBytes * Height / sizeof(float)), StrideBytes / sizeof(float));
        }
        finally { if (added) frame.DangerousRelease(); }
    }

    /// <summary>Release the decoded frame after the final pixel reader.</summary>
    public void Dispose() => frame.Dispose();
}
