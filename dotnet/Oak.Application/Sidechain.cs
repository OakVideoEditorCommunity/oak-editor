using Quercus;

namespace Oak.Application;

public sealed record SidechainChoice(ulong? Id, string Label, bool Available);

public static class SidechainOptions
{
    public static SidechainChoice[] Create(IEnumerable<SidechainTrackOption> tracks, ulong ownTrack, ulong? selected,
        string automaticLabel, string unavailableLabel)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        selected = selected == 0 ? null : selected;
        var choices = new List<SidechainChoice> { new(null, automaticLabel, true) };
        var seen = new HashSet<ulong>();
        foreach (var track in tracks)
        {
            if (track.Id == 0 || track.Id == ownTrack || !seen.Add(track.Id)) continue;
            choices.Add(new(track.Id, track.Label, true));
        }
        if (selected.HasValue && !seen.Contains(selected.Value))
            choices.Add(new(selected, FormattableString.Invariant($"{unavailableLabel} (#{selected.Value})"), false));
        return choices.ToArray();
    }
}

public sealed partial class ProjectDocument
{
    public IReadOnlyList<SidechainTrackOption> SidechainTracks(AudioChain chain) => session.SidechainTracks(chain);
}
