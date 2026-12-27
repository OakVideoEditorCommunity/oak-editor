using Quercus;

namespace Oak.Application;

public sealed record SpeechClipSource(string Name, ulong Viewer, double Start, double Duration, double CaptionOffset)
{
    /// <summary>Convert a source boundary to seconds.</summary>
    private static double Seconds(Rational time) => time.Denominator > 0
        ? (double)time.Numerator / time.Denominator : double.NaN;

    /// <summary>Resolve the selected clip to an available recognition source.</summary>
    public static SpeechClipSource? Select(IEnumerable<TimelineTrack> tracks, ulong? primaryClip,
        IReadOnlyDictionary<ulong, Footage> sources, Func<ulong, IReadOnlyList<ulong>> linked)
    {
        if (primaryClip is not ulong primary) return null;
        var rows = tracks.ToArray();
        var primaryTrack = rows.FirstOrDefault(track => track.Blocks.Any(block => block.Id == primary));
        var primaryBlock = primaryTrack?.Blocks.FirstOrDefault(block => block.Id == primary);
        if (primaryTrack == null || primaryBlock is not { IsClip: true } selected) return null;
        var candidates = new List<(TimelineTrack Track, TimelineBlock Block)>();
        foreach (ulong id in new[] { primary }.Concat(linked(primary)).Distinct())
            foreach (var track in rows)
            {
                var block = track.Blocks.FirstOrDefault(item => item.Id == id);
                if (block is { IsClip: true, FootageId: ulong footage } &&
                    sources.TryGetValue(footage, out var source) && source.HasAudio)
                    candidates.Add((track, block));
            }
        var ordered = candidates.OrderBy(row => row.Block.Id == primary ? 0 : row.Track.Media == TrackMedia.Audio ? 1 : 2)
            .ToArray();
        if (ordered.Length == 0) return null;
        var chosen = ordered[0].Block;
        double start = Seconds(chosen.MediaIn);
        double duration = Seconds(chosen.End) - Seconds(chosen.Start);
        double offset = Seconds(chosen.Start) - start;
        if (!double.IsFinite(start) || start < 0 || !double.IsFinite(duration) || duration <= 0 ||
            !double.IsFinite(offset)) return null;
        return new(selected.Name, chosen.FootageId!.Value, start, duration, offset);
    }
}
