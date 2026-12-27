using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Read track-wide processing separately from clip automation.</summary>
    public TrackAudioChain TrackAudioEffects(ulong sequence, ulong track) => session.TrackAudioEffects(sequence, track);

    /// <summary>Submit the edited track chains within a single document change.</summary>
    public void CommitTrackAudioEffects(IEnumerable<TrackAudioChanges> changes) =>
        Change(() => session.CommitTrackAudioEffects(changes));
}
