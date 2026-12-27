namespace Quercus;

public sealed partial class EditorSession
{
    /// <summary>Generate a 1 kHz, −20 dBFS stereo reference at the sequence
    /// playhead. Keep the WAV after undo so redo and saved projects can read it.</summary>
    public void PlaceTestTone(ulong sequence, long start, string path, ExportReplacement? replacement = null)
    {
        CheckAccess();
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        if (!SupportsTestTone(rate)) throw new ArgumentOutOfRangeException(nameof(sequence),
            "A test tone requires at least 0.1 frame per second.");
        long frames = GeneratorFrames(rate);
        long end = checked(start + frames);
        CheckTitleRange(rate, start, end);
        var samples = checked((int)(((Int128)frames * rate.Denominator * 48000 + rate.Numerator - 1) / rate.Numerator));
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .wav file");
        SelectSequence(sequence);
        var track = (nuint)Tracks(sequence).Count(t => t.Media == TrackMedia.Audio);
        BeginEditGroup("Add test tone");
        try
        {
            // The user owns the completed WAV even if a later import fails.
            // Never delete or replace that file during project rollback.
            WriteTestTone(path, samples, replacement);
            var source = Import(path);
            AddTrack(TrackMedia.Audio);
            PlaceAudio(source, track, start, end);
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }

    /// <summary>Round five seconds to the nearest frame, as for a Rust generator drop.</summary>
    public static long GeneratorFrames(Rational rate)
    {
        if (rate.Numerator <= 0 || rate.Denominator <= 0) throw new ArgumentOutOfRangeException(nameof(rate));
        return Math.Max(1, checked((long)Math.Round(5.0 * rate.Numerator / rate.Denominator, MidpointRounding.AwayFromZero)));
    }

    /// <summary>Bound a single reference clip to ten seconds, even at one frame per clip.</summary>
    public static bool SupportsTestTone(Rational rate) =>
        rate.Denominator > 0 && (Int128)rate.Numerator * 10 >= rate.Denominator;

    /// <summary>Write a deterministic tone file for placement as ordinary audio media.</summary>
    internal static void WriteTestTone(string path, int frames, ExportReplacement? replacement = null)
    {
        if (frames is < 1 or > 480000) throw new ArgumentOutOfRangeException(nameof(frames));
        using var buffer = new MemoryStream(44 + frames * 4);
        using var wave = new BinaryWriter(buffer);
        wave.Write("RIFF"u8);
        wave.Write(36 + frames * 4);
        wave.Write("WAVEfmt "u8);
        wave.Write(16);
        wave.Write((short)1);
        wave.Write((short)2);
        wave.Write(48000);
        wave.Write(48000 * 4);
        wave.Write((short)4);
        wave.Write((short)16);
        wave.Write("data"u8);
        wave.Write(frames * 4);
        for (int i = 0; i < frames; i++)
        {
            short value = (short)Math.Round(short.MaxValue * 0.1 * Math.Sin(Math.Tau * (i % 48) / 48));
            wave.Write(value);
            wave.Write(value);
        }
        // Publish only complete media and never overwrite a user's existing file.
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (output) buffer.WriteTo(output);
            ExportReplacement.Publish(temp, path, replacement, CancellationToken.None);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
