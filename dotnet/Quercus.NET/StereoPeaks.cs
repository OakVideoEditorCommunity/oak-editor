namespace Quercus;

/// <summary>Peak sample levels in dBFS, measured on up to 20 ms of 48 kHz stereo.</summary>
public readonly record struct StereoPeaks(double Left, double Right)
{
    public const int Frames = 960;
    public static StereoPeaks Silence => new(-200, -200);

    /// <summary>Measure left and right peaks from an interleaved stereo window.</summary>
    public static unsafe StereoPeaks Analyze(ReadOnlySpan<float> interleaved)
    {
        if (interleaved.Length is 0 or > Frames * 2 || interleaved.Length % 2 != 0)
            throw new ArgumentException("Expected 1 to 960 stereo frames");
        int frames = interleaved.Length / 2;
        float* data = stackalloc float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            data[i] = interleaved[2 * i];
            data[frames + i] = interleaved[2 * i + 1];
        }
        float** planes = stackalloc float*[2] { data, data + frames };
        ChannelStats* channels = stackalloc ChannelStats[2];
        QuercusLevelStats summary;
        if (Native.audio_levelmeter_analyze(planes, (nuint)frames, 2, channels, &summary) == 0)
            throw new InvalidDataException("Cannot measure output");
        return new(channels[0].peak_db, channels[1].peak_db);
    }
}
