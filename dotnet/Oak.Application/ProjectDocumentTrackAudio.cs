using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public TrackAudioChain TrackAudioEffects(ulong sequence, ulong track) => session.TrackAudioEffects(sequence, track);

    public void CommitTrackAudioEffects(IEnumerable<TrackAudioChanges> changes) =>
        Change(() => session.CommitTrackAudioEffects(changes));
}
