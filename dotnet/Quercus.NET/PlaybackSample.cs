using System.Text;

namespace Quercus;

[Flags]
public enum PreviewMedia { Unknown = 0, Original = 1, Proxy = 2 }

/// <summary>Process-wide decoder activity between successive reads.</summary>
public readonly record struct PlaybackSample(long Frames, long Microseconds, PreviewMedia Media, string Decoders, string Device);

public static partial class EngineLifetime
{
    private static bool supportsPlaybackSample;

    /// <summary>The window's single active transport owns the interval. Older
    /// engines have no counters and must not be reported as software decoding.</summary>
    public static unsafe PlaybackSample TakePlaybackSample()
    {
        if (!supportsPlaybackSample) return default;
        const int capacity = 4096;
        byte* bytes = stackalloc byte[capacity];
        int length = Native.render_take_playback_sample(bytes, capacity);
        if (length < 0 || length >= capacity) return default;
        string[] fields = Encoding.UTF8.GetString(bytes, length).Split('\n', 5);
        return fields.Length == 5 && long.TryParse(fields[0], out long count)
            && long.TryParse(fields[1], out long time) && int.TryParse(fields[2], out int media)
            ? new(count, time, (PreviewMedia)media, fields[3], fields[4]) : default;
    }
}
