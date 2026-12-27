using System.Text;

namespace Quercus;

/// <summary>A completed mono PCM take. Keep the file when undoing the timeline edit.</summary>
public sealed record Recording(string Path, int Rate, int Samples)
{
    internal const int Limit = 536870912;
    public bool AtLimit => Samples == Limit;

    /// <summary>All operations on the input stream, including destruction, run on
    /// the same worker. Stop drains the queue. Cancellation discards the take.</summary>
    public static Task<Recording> Start(string path, string device, CancellationToken stop, CancellationToken cancel, ExportReplacement? replacement = null) =>
        Task.Factory.StartNew(() => Capture(System.IO.Path.GetFullPath(path), device, stop, cancel, replacement),
            cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Record from the selected device into a staged audio file.</summary>
    private static unsafe Recording Capture(string path, string device, CancellationToken stop, CancellationToken cancel, ExportReplacement? replacement)
    {
        if (!string.Equals(System.IO.Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Expected a .wav file");
        ExportReplacement.Validate(path, replacement);
        var name = Encoding.UTF8.GetBytes(device);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".wav";
        bool complete = false;
        using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);
        try
        {
            file.Position = 44;
            cancel.ThrowIfCancellationRequested();
            if (stop.IsCancellationRequested) throw new InvalidOperationException("Recording stopped before start");
            int rate = 0, samples = 0;
            nint input;
            fixed (byte* p = name) input = Native.capture_open(p, (nuint)name.Length, &rate);
            if (input == 0) throw new IOException("Audio input unavailable");
            try
            {
                var buffer = new float[16384];
                using var writer = new BinaryWriter(file, Encoding.UTF8, true);
                bool draining = false;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!draining && stop.IsCancellationRequested)
                    {
                        Native.capture_stop(input);
                        draining = true;
                    }
                    int count;
                    fixed (float* p = buffer) count = Native.capture_read(input, p, (nuint)buffer.Length);
                    if (count < 0) throw new IOException("Audio input failed or overflowed");
                    if (count == 0)
                    {
                        if (draining) break;
                        Thread.Sleep(10);
                        continue;
                    }
                    samples = Append(writer, samples, buffer.AsSpan(0, count));
                    if (samples == Limit) break;
                }
                WriteHeader(writer, rate, samples);
            }
            finally { Native.capture_release(input); }
            file.Dispose();
            cancel.ThrowIfCancellationRequested();
            complete = true;
            Publish(temp, path, replacement);
            return new(path, rate, samples);
        }
        finally { file.Dispose(); if (!complete) File.Delete(temp); }
    }

    // A competing save may have claimed the requested name during capture.
    // Preserve the finalized WAV under its unique name in that case.
    /// <summary>Move the finished recording into place and clean up on failure.</summary>
    internal static void Publish(string temp, string path, ExportReplacement? replacement = null)
    {
        try { ExportReplacement.Publish(temp, path, replacement, CancellationToken.None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Could not rename the completed recording. Saved at {temp}", e);
        }
    }

    /// <summary>Append captured samples while tracking the size needed for the final header.</summary>
    internal static int Append(BinaryWriter writer, int written, ReadOnlySpan<float> samples)
    {
        int accepted = Math.Min(samples.Length, Limit - written);
        WriteSamples(writer, samples[..accepted]);
        return written + accepted;
    }

    /// <summary>Encode incoming samples in the recording’s on-disk representation.</summary>
    internal static void WriteSamples(BinaryWriter writer, ReadOnlySpan<float> samples)
    {
        foreach (var value in samples)
            writer.Write((short)Math.Clamp(MathF.Round(value * 32768), short.MinValue, short.MaxValue));
    }

    /// <summary>Write the audio format and payload size from the final sample count.</summary>
    internal static void WriteHeader(BinaryWriter writer, int rate, int samples)
    {
        if (samples <= 0) throw new IOException("No audio received");
        writer.Seek(0, SeekOrigin.Begin);
        writer.Write("RIFF"u8);
        writer.Write(checked(36 + samples * 2));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(checked(rate * 2));
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
    }

    /// <summary>Convert recording duration to a sequence frame count using its actual sample
    /// rate.</summary>
    internal long Frames(Rational rate)
    {
        if (Rate <= 0 || Samples <= 0 || rate.Numerator <= 0 || rate.Denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(rate));
        return checked((long)((Int128)Samples * rate.Numerator / ((Int128)Rate * rate.Denominator)));
    }
}

public sealed partial class EditorSession
{
    /// <summary>Only place complete frames and never overwrite clips to make room.</summary>
    public void PlaceRecording(ulong sequence, ulong track, long start, Recording take)
    {
        CheckAccess();
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        long end = checked(start + take.Frames(rate));
        CheckTitleRange(rate, start, end);
        var lane = Tracks(sequence).Single(t => t.Id == track && t.Media == TrackMedia.Audio);
        if (lane.Locked) throw new InvalidOperationException("Locked audio track");
        CheckTitleGaps(ClipMove.Spans([lane], rate), rate, start, end);
        SelectSequence(sequence);
        BeginEditGroup("Record audio");
        try { PlaceAudio(Import(take.Path), (nuint)lane.Index, start, end); }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }
}
