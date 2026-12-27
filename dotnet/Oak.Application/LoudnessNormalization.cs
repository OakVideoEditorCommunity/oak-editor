using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Measure sequence loudness without applying gain, allowing an unavailable reading.</summary>
    public LoudnessMeasurement? MeasureLoudness(ulong sequence)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return session.MeasureLoudness(sequence);
    }

    /// <summary>Apply the requested loudness target to the sequence and return the normalization
    /// result.</summary>
    public LoudnessNormalization NormalizeSequenceLoudness(ulong sequence, double targetLufs, double? maxTruePeakDbfs)
    {
        CheckLoudnessAccess();
        var result = session.NormalizeSequenceLoudness(sequence, targetLufs, maxTruePeakDbfs);
        if (result.Applied) RecordChange();
        return result;
    }

    /// <summary>Limit normalization to one clip in its owning sequence.</summary>
    public LoudnessNormalization NormalizeClipLoudness(ulong sequence, ulong clip, double targetLufs,
        double? maxTruePeakDbfs)
    {
        CheckLoudnessAccess();
        var result = session.NormalizeClipLoudness(sequence, clip, targetLufs, maxTruePeakDbfs);
        if (result.Applied) RecordChange();
        return result;
    }

    /// <summary>Keep loudness operations out of an invalid document or transaction state.</summary>
    private void CheckLoudnessAccess()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Extension transaction in progress");
    }
}
