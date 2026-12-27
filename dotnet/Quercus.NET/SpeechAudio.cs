namespace Quercus;

/// <summary>Band-limited speech downmix from interleaved 48 kHz stereo to mono 16 kHz.</summary>
public static class SpeechAudio
{
    private const int Taps = 127;
    private const int Half = (Taps - 1) / 2;
    private const double InputRate = 48000;
    private const double Cutoff = 7000;
    private static readonly double[] Kernel = BuildKernel();

    /// <summary>Downmix and decimate stereo samples to exactly
    /// <c>floor(stereo.Length / 6)</c> mono samples. Non-finite inputs become
    /// zero and values are clamped to [-1, 1].</summary>
    /// <exception cref="ArgumentException">The span contains an odd sample count.</exception>
    public static float[] Downsample(ReadOnlySpan<float> stereo)
    {
        if (stereo.Length % 2 != 0)
            throw new ArgumentException("Expected complete interleaved stereo frames", nameof(stereo));
        var output = new float[stereo.Length / 6];
        if (output.Length == 0) return output;

        int frames = stereo.Length / 2;
        var mono = new float[frames];
        for (int i = 0; i < frames; i++)
            mono[i] = 0.5f * (Sanitize(stereo[2 * i]) + Sanitize(stereo[2 * i + 1]));

        for (int i = 0; i < output.Length; i++)
        {
            int center = 3 * i;
            double sum = 0;
            for (int tap = 0; tap < Taps; tap++)
            {
                // Replicate edge frames so short clips do not lose DC.
                int frame = Math.Clamp(center + tap - Half, 0, frames - 1);
                sum += Kernel[tap] * mono[frame];
            }
            output[i] = (float)Math.Clamp(sum, -1.0, 1.0);
        }
        return output;
    }

    /// <summary>Clamp PCM samples and substitute silence for nonfinite values.</summary>
    private static float Sanitize(float sample) =>
        float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0f;

    // 127-tap Blackman-windowed sinc low-pass; 7 kHz leaves the speech band
    // intact and strongly rejects content above the 8 kHz output Nyquist.
    /// <summary>Prepare filter coefficients for speech-rate resampling.</summary>
    private static double[] BuildKernel()
    {
        var kernel = new double[Taps];
        double scale = 2 * Cutoff / InputRate;
        double total = 0;
        for (int i = 0; i < Taps; i++)
        {
            int n = i - Half;
            double x = scale * n;
            double sinc = n == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            double phase = 2 * Math.PI * i / (Taps - 1);
            double window = 0.42 - 0.5 * Math.Cos(phase) + 0.08 * Math.Cos(2 * phase);
            kernel[i] = scale * sinc * window;
            total += kernel[i];
        }
        for (int i = 0; i < Taps; i++) kernel[i] /= total;
        return kernel;
    }
}
