using System.Text;

namespace Quercus;

public readonly record struct AudioPeak(float Low, float High);

/// <summary>Source envelope across all channels, before timeline effects.</summary>
public sealed class Waveform
{
    private readonly AudioPeak[] points;
    private readonly double frequency;
    /// <summary>Associate peak samples with their time resolution.</summary>
    internal Waveform(AudioPeak[] points, double frequency) => (this.points, this.frequency) = (points, frequency);
    public int Count => points.Length;

    /// <summary>Aggregate peaks across a time interval regardless of endpoint order.</summary>
    public AudioPeak Range(double start, double end)
    {
        double a = Math.Min(start, end) * frequency, b = Math.Max(start, end) * frequency;
        if (!(a < Count && b > 0 && a < b)) return default;
        int first = (int)Math.Max(0, a), last = (int)Math.Min(Count, Math.Ceiling(b));
        float low = 0, high = 0;
        for (int i = first; i < last; i++)
        {
            low = Math.Min(low, points[i].Low);
            high = Math.Max(high, points[i].High);
        }
        return new(low, high);
    }

    /// <summary>Blocking worker call. The ordinal counts audio streams only.</summary>
    public static unsafe Waveform Extract(string file, int ordinal = 0, CancellationToken cancel = default)
    {
        return ExtractCore(file, ordinal, cancel, 0);
    }

    /// <summary>Extract peaks for one stream while monitoring cancellation.</summary>
    internal static unsafe Waveform ExtractCore(string file, int ordinal, CancellationToken cancel, int seconds)
    {
        cancel.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        var bytes = Encoding.UTF8.GetBytes(file);
        ulong task;
        fixed (byte* p = bytes) task = seconds > 0
            ? Native.task_waveform_prefix(p, (nuint)bytes.Length, ordinal, 256, seconds)
            : Native.task_waveform_extract(p, (nuint)bytes.Length, ordinal, 256);
        if (task == 0) throw new IOException("Cannot start waveform task");
        try
        {
            using var registration = cancel.Register(() => Native.task_cancel(task));
            bool success = Native.task_wait(task) != 0;
            cancel.ThrowIfCancellationRequested();
            if (!success) throw new IOException("Waveform extraction failed");
            nint data = Native.task_take_waveform(task);
            if (data == 0) throw new InvalidDataException("Missing waveform");
            try
            {
                WaveformInfo info;
                if (Native.waveform_info(data, &info) == 0 || info.channels <= 0 || info.sample_rate <= 0 ||
                    info.samples_per_point <= 0 || info.point_count is 0 or > 4_000_000)
                    throw new InvalidDataException("Invalid or oversized waveform");
                var peaks = new AudioPeak[(int)info.point_count];
                for (int i = 0; i < peaks.Length; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    float low = 0, high = 0;
                    for (int c = 0; c < info.channels; c++)
                    {
                        MinMax pair;
                        if (Native.waveform_point_at(data, (nuint)i, c, &pair) == 0)
                            throw new InvalidDataException("Missing waveform point");
                        low = Math.Min(low, pair.min);
                        high = Math.Max(high, pair.max);
                    }
                    peaks[i] = new(low, high);
                }
                return new(peaks, (double)info.sample_rate / info.samples_per_point);
            }
            finally { Native.waveform_release(data); }
        }
        finally { Native.task_release(task); }
    }
}

public sealed record AudioSource(string Path, double MediaIn, double Duration, double Speed, bool Reversed)
{
    /// <summary>Translate a timeline offset to source time with speed and reverse playback.</summary>
    public double Time(double offset) => MediaIn + (Reversed ? Duration - offset * Speed : offset * Speed);
}
