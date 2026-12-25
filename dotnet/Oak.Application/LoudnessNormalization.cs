using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public LoudnessMeasurement? MeasureLoudness(ulong sequence)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return session.MeasureLoudness(sequence);
    }

    public LoudnessNormalization NormalizeSequenceLoudness(ulong sequence, double targetLufs, double? maxTruePeakDbfs)
    {
        CheckLoudnessAccess();
        var result = session.NormalizeSequenceLoudness(sequence, targetLufs, maxTruePeakDbfs);
        if (result.Applied) RecordChange();
        return result;
    }

    public LoudnessNormalization NormalizeClipLoudness(ulong sequence, ulong clip, double targetLufs,
        double? maxTruePeakDbfs)
    {
        CheckLoudnessAccess();
        var result = session.NormalizeClipLoudness(sequence, clip, targetLufs, maxTruePeakDbfs);
        if (result.Applied) RecordChange();
        return result;
    }

    private void CheckLoudnessAccess()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (extensionGroup) throw new InvalidOperationException("Extension transaction in progress");
    }
}
