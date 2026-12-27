namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Measure integrated loudness for the selected sequence.</summary>
    public LoudnessMeasurement? MeasureLoudness(ulong sequence)
    {
        CheckAccess();
        ActivateSequence(sequence);
        TimeRange range = LoudnessRange(sequence);
        QuercusLoudness raw;
        lock (sessionGate)
            if (Native.editor_measure_loudness(session, &range, &raw) == 0) return null;
        return new(raw.integrated_lufs, raw.peak_dbfs);
    }

    /// <summary>Apply sequence normalization against the selected loudness constraints.</summary>
    public LoudnessNormalization NormalizeSequenceLoudness(ulong sequence, double targetLufs, double? maxTruePeakDbfs)
    {
        CheckAccess();
        LoudnessOptions.ValidateTargets(targetLufs, maxTruePeakDbfs);
        ActivateSequence(sequence);
        TimeRange range = LoudnessRange(sequence);
        QuercusLoudnessNormalization raw;
        lock (sessionGate)
            if (Native.editor_normalize_loudness(session, &range, targetLufs, maxTruePeakDbfs.HasValue ? (byte)1 : (byte)0,
                maxTruePeakDbfs ?? 0, &raw) == 0)
                throw new InvalidOperationException(
                    "Could not normalize sequence loudness (audio may be silent or unmeasurable)");
        return LoudnessResult(raw);
    }

    /// <summary>Restrict normalization to one audio clip.</summary>
    public LoudnessNormalization NormalizeClipLoudness(ulong sequence, ulong clip, double targetLufs,
        double? maxTruePeakDbfs)
    {
        CheckAccess();
        LoudnessOptions.ValidateTargets(targetLufs, maxTruePeakDbfs);
        var track = Tracks(sequence).SingleOrDefault(t => t.Media != TrackMedia.Subtitle &&
            t.Blocks.Any(b => b.IsClip && b.Id == clip)) ?? throw new ArgumentException("Missing timeline clip", nameof(clip));
        if (track.Locked) throw new InvalidOperationException("Selected clip is on a locked track");
        ActivateSequence(sequence);
        QuercusLoudnessNormalization raw;
        lock (sessionGate)
            if (Native.editor_normalize_clip_loudness(session, clip, targetLufs, maxTruePeakDbfs.HasValue ? (byte)1 : (byte)0,
                maxTruePeakDbfs ?? 0, &raw) == 0)
                throw new InvalidOperationException(
                    "Could not normalize clip loudness (clip may be silent, disabled, animated, or have non-linear audio effects)");
        return LoudnessResult(raw);
    }

    /// <summary>Resolve the interval used for loudness analysis.</summary>
    private TimeRange LoudnessRange(ulong sequence)
    {
        Rational length = SequenceLength(sequence);
        if (length.Numerator <= 0 || length.Denominator <= 0) throw new InvalidOperationException("Empty sequence");
        return new() { in_ = new(0, 1), @out = length };
    }

    /// <summary>Translate native measurement status into the managed result.</summary>
    private static LoudnessNormalization LoudnessResult(QuercusLoudnessNormalization raw)
    {
        var result = new LoudnessNormalization(raw.measured_lufs, raw.measured_peak_dbfs, raw.gain_db,
            raw.linear_gain, raw.peak_clamped != 0, raw.applied != 0);
        if (!double.IsFinite(result.MeasuredLufs) || !double.IsFinite(result.MeasuredPeakDbfs) ||
            !double.IsFinite(result.GainDb) || !double.IsFinite(result.LinearGain) || result.LinearGain <= 0)
            throw new InvalidDataException("Invalid loudness normalization result");
        return result;
    }
}
