using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public Task<SyncPosition[]> AnalyzeSync(ulong sequence, ulong[] clips, SyncMethod method, CancellationToken cancel)
    {
        var windows = session.SyncWindows(sequence, clips, method);
        return Track(Task.Run(() => method == SyncMethod.SourceTime
            ? Synchronization.SourceTimes(windows)
            : Synchronization.Waveforms(windows, method == SyncMethod.WaveformAndSpeed, cancel), cancel));
    }

    public void Synchronize(ulong sequence, long revision, SyncPosition[] positions)
    {
        if (revision != Revision) throw new InvalidOperationException("Timeline changed while synchronizing");
        Change(() => session.ApplySync(sequence, positions));
    }
}
