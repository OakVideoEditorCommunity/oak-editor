using Quercus;
using Xunit;

public class BufferShapeTests
{
    [Fact]
    public void ProxyExpandsInPlaceWithoutOverwritingUnreadRows()
    {
        var pixels = new float[5 * 3 * 4];
        for (int i = 0; i < 16; ++i) pixels[i] = i;
        BufferShape.ExpandProxy(pixels, 2, 2, 5, 3);
        for (int y = 0; y < 3; ++y)
            for (int x = 0; x < 5; ++x)
                for (int c = 0; c < 4; ++c)
                    Assert.Equal((y * 2 / 3 * 2 + x * 2 / 5) * 4 + c, pixels[(y * 5 + x) * 4 + c]);
        Assert.Throws<ArgumentException>(() => BufferShape.ExpandProxy(pixels, 8, 8, 5, 3));
    }

    [Fact]
    public void AcceptsPackedAudioVideoAndPaddedDecoderRows()
    {
        BufferShape.Audio(new() { sample_rate = 48000, channel_count = 2, channel_layout = 3, sample_count = 200 }, 100);
        Assert.Equal((nuint)128, BufferShape.Camera(new() { width = 4, height = 2, linesize = 64, byte_count = 128 }, 4, 2));
        BufferShape.Decoded(4, 2, 80, 160);
    }

    [Theory]
    [InlineData(0, 48000, 2, 3, 0)]
    [InlineData(100, 44100, 2, 3, 200)]
    [InlineData(100, 48000, 1, 3, 200)]
    [InlineData(100, 48000, 2, 4, 200)]
    [InlineData(100, 48000, 2, 3, 199)]
    [InlineData(100, 48000, 2, 3, 201)]
    public void RejectsWrongAudioShape(int frames, int rate, int channels, int layout, int samples)
    {
        AudioBlockInfo info = new() { sample_rate = rate, channel_count = channels, channel_layout = (ulong)layout,
            sample_count = (nuint)samples };
        Assert.Throws<InvalidDataException>(() => BufferShape.Audio(info, frames));
    }

    [Theory]
    [InlineData(0, 2, 0, 0, 0)]
    [InlineData(4, 0, 0, 64, 0)]
    [InlineData(3, 2, 0, 64, 128)]
    [InlineData(4, 1, 0, 64, 128)]
    [InlineData(4, 2, 1, 64, 128)]
    [InlineData(4, 2, 0, 80, 160)]
    [InlineData(4, 2, 0, 64, 127)]
    [InlineData(4, 2, 0, 64, 129)]
    public void RequiresExactCameraBuffer(int width, int height, int format, int stride, int bytes)
    {
        VideoFrameInfo info = new() { width = 4, height = 2, pixel_format = format,
            linesize = stride, byte_count = (nuint)bytes };
        Assert.Throws<InvalidDataException>(() => BufferShape.Camera(info, width, height));
    }

    [Theory]
    [InlineData(0, 2, 64, 128)]
    [InlineData(4, -1, 64, 128)]
    [InlineData(4, 2, 60, 128)]
    [InlineData(4, 2, 65, 130)]
    [InlineData(4, 2, 64, 127)]
    public void RejectsUnsafeStride(int width, int height, int stride, int allocation) =>
        Assert.Throws<InvalidDataException>(() => BufferShape.Decoded(width, height, stride, (nuint)allocation));

    [Fact]
    public void RejectsOverflowBeforeExposingSpan()
    {
        Assert.Throws<OverflowException>(() => BufferShape.Decoded(int.MaxValue, 2, 64, nuint.MaxValue));
        Assert.Throws<OverflowException>(() => BufferShape.Decoded(4, int.MaxValue, 64, nuint.MaxValue));
    }
}
