using Quercus;
using Xunit;

public class SpeechAudioTests
{
    /// <summary>Count only complete decimation intervals.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(4, 0)]
    [InlineData(6, 1)]
    [InlineData(8, 1)]
    [InlineData(10, 1)]
    [InlineData(12, 2)]
    [InlineData(14, 2)]
    [InlineData(16, 2)]
    [InlineData(18, 3)]
    [InlineData(96, 16)]
    [InlineData(98, 16)]
    [InlineData(100, 16)]
    [InlineData(102, 17)]
    public void OutputLengthIsExactFloorOfSixths(int samples, int expected)
    {
        Assert.Equal(expected, SpeechAudio.Downsample(new float[samples]).Length);
    }

    /// <summary>Require complete stereo pairs.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(13)]
    [InlineData(101)]
    public void RejectsOddSampleCount(int samples)
    {
        Assert.Throws<ArgumentException>(() => SpeechAudio.Downsample(new float[samples]));
    }

    /// <summary>Use equal left and right weights.</summary>
    [Fact]
    public void AveragesStereoChannelsToMono()
    {
        const int frames = 4800;
        var stereo = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            stereo[2 * i] = 0.8f;
            stereo[2 * i + 1] = 0.4f;
        }
        var output = SpeechAudio.Downsample(stereo);
        Assert.Equal(frames / 3, output.Length);
        Assert.All(output, sample => Assert.InRange(sample, 0.59999f, 0.60001f));
    }

    /// <summary>Replace invalid signal input before filtering.</summary>
    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void ReplacesNonFiniteInputWithSilence(float bad)
    {
        var stereo = new float[600 * 2];
        Array.Fill(stereo, bad);
        var output = SpeechAudio.Downsample(stereo);
        Assert.Equal(200, output.Length);
        Assert.All(output, sample => Assert.Equal(0f, sample));
    }

    /// <summary>Preserve valid samples on the opposite channel.</summary>
    [Fact]
    public void SanitizesOnlyTheNonFiniteChannel()
    {
        const int frames = 300;
        var stereo = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            stereo[2 * i] = float.NaN;
            stereo[2 * i + 1] = 0.5f;
        }
        var output = SpeechAudio.Downsample(stereo);
        Assert.Equal(frames / 3, output.Length);
        Assert.All(output, sample => Assert.InRange(sample, 0.24999f, 0.25001f));
    }

    /// <summary>Limit excessive source amplitudes.</summary>
    [Theory]
    [InlineData(4f, 1f)]
    [InlineData(-4f, -1f)]
    [InlineData(float.MaxValue, 1f)]
    [InlineData(float.MinValue, -1f)]
    public void ClampsOutOfRangeInput(float input, float expected)
    {
        var stereo = new float[600 * 2];
        Array.Fill(stereo, input);
        var output = SpeechAudio.Downsample(stereo);
        Assert.All(output, sample => Assert.InRange(sample, expected - 0.00001f, expected + 0.00001f));
    }

    /// <summary>Keep mixed output finite and bounded.</summary>
    [Fact]
    public void MixedInputAlwaysProducesFiniteClampedSamples()
    {
        float[] values = [float.NaN, float.PositiveInfinity, float.NegativeInfinity,
            float.MaxValue, float.MinValue, 0.75f, -0.75f];
        var stereo = new float[600 * 2];
        for (int i = 0; i < stereo.Length; i++) stereo[i] = values[i % values.Length];
        var output = SpeechAudio.Downsample(stereo);
        Assert.Equal(200, output.Length);
        Assert.All(output, sample =>
            Assert.True(float.IsFinite(sample) && sample >= -1f && sample <= 1f));
    }

    /// <summary>Limit overshoot introduced by the filter.</summary>
    [Fact]
    public void ClampsFilterRingingForFullScaleSquareWave()
    {
        const int frames = 4800;
        var stereo = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float value = (i / 12) % 2 == 0 ? 1f : -1f;
            stereo[2 * i] = value;
            stereo[2 * i + 1] = value;
        }
        var output = SpeechAudio.Downsample(stereo);
        Assert.All(output, sample =>
            Assert.True(float.IsFinite(sample) && sample >= -1f && sample <= 1f));
    }

    /// <summary>Attenuate frequencies above the output Nyquist limit.</summary>
    [Theory]
    [InlineData(9000)]
    [InlineData(12000)]
    [InlineData(15000)]
    public void SuppressesHighFrequencyAliasing(double frequency)
    {
        const int frames = 48000;
        var low = Sine(frames, 1000, 0.5f);
        var high = Sine(frames, frequency, 0.5f);
        var lowOut = SpeechAudio.Downsample(low);
        var highOut = SpeechAudio.Downsample(high);
        Assert.Equal(16000, lowOut.Length);
        Assert.Equal(16000, highOut.Length);
        Assert.InRange(Rms(lowOut, 32, 15968), 0.34, 0.37);
        Assert.True(Rms(highOut, 32, 15968) < 0.001);
    }

    /// <summary>Preserve original input across repeat conversions.</summary>
    [Fact]
    public void ProducesDeterministicOutputWithoutMutatingInput()
    {
        const int frames = 1200;
        var stereo = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float left = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / 48000));
            float right = (float)(0.3 * Math.Cos(2 * Math.PI * 1000 * i / 48000));
            stereo[2 * i] = left;
            stereo[2 * i + 1] = right;
        }
        var copy = stereo.ToArray();
        var first = SpeechAudio.Downsample(stereo);
        SpeechAudio.Downsample(Sine(frames, 12000, 1f));
        var second = SpeechAudio.Downsample(copy);
        Assert.Equal(first, second);
        Assert.Equal(copy, stereo);
    }

    /// <summary>Generate a deterministic tone for frequency checks.</summary>
    private static float[] Sine(int frames, double frequency, float amplitude)
    {
        var stereo = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float sample = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / 48000));
            stereo[2 * i] = sample;
            stereo[2 * i + 1] = sample;
        }
        return stereo;
    }

    /// <summary>Measure signal power after filtering.</summary>
    private static double Rms(float[] samples, int start, int end)
    {
        double sum = 0;
        for (int i = start; i < end; i++) sum += samples[i] * (double)samples[i];
        return Math.Sqrt(sum / (end - start));
    }
}
