using System.Text.Json.Nodes;

namespace Quercus;

public sealed partial class Captions
{
    /// <summary>Copy a cue from another caption snapshot, retaining its duration,
    /// effective style, word timing, and metadata with a fresh identity.</summary>
    public Captions PasteCue(Captions source, Guid cueId, int targetTrack, long start)
        => PasteCues(source, [(cueId, targetTrack, start)]);

    // Read all source cues from the original snapshot even for an overlapping
    // paste on the same track. Clone and validate the destination only once.
    /// <summary>Paste copied cues at the destination using the clipboard timing contract.</summary>
    public Captions PasteCues(Captions source, IEnumerable<(Guid Id, int Track, long Start)> placements)
        => PlaceCues(source, placements.Select(p => (p.Id, p.Track, p.Start, (long?)null)), false);

    /// <summary>Translate clipboard cue ranges into the target track and time base.</summary>
    public Captions PasteCues(Captions source, IEnumerable<(Guid Id, int Track, long Start, long End)> placements)
        => PlaceCues(source, placements.Select(p => (p.Id, p.Track, p.Start, (long?)p.End)), false);

    /// <summary>Map absolute boundaries between rates so adjacent cues share the same cut.</summary>
    public static long ConvertFrame(long frame, Rational sourceRate, Rational targetRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        if (sourceRate.Numerator <= 0 || sourceRate.Denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceRate));
        if (targetRate.Numerator <= 0 || targetRate.Denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetRate));
        var n = (Int128)frame * sourceRate.Denominator * targetRate.Numerator;
        var d = (Int128)sourceRate.Numerator * targetRate.Denominator;
        return checked((long)((n + d / 2) / d));
    }

    /// <summary>Open a gap for an inserted caption interval.</summary>
    public Captions InsertRange(long start, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        var tail = Tracks.Where(t => !t.Locked).SelectMany(t => t.Cues)
            .Where(c => c.Start >= start).Select(c => c.Id).ToHashSet();
        return tail.Count == 0 ? this : MoveCues(tail, length, 0);
    }

    /// <summary>Reposition the selected cues together while preserving their relative timing.</summary>
    public Captions MoveCues(IReadOnlySet<Guid> ids, long shift, int trackOffset)
    {
        var placements = Tracks.SelectMany((track, i) => track.Cues.Where(c => ids.Contains(c.Id))
            .Select(c => (c.Id, Track: i + trackOffset, Start: checked(c.Start + shift))));
        return RemoveCues(ids).PlaceCues(this,
            placements.Select(p => (p.Id, p.Track, p.Start, (long?)null)), true);
    }

    /// <summary>Apply cue placement against existing intervals on each destination track.</summary>
    private Captions PlaceCues(Captions source, IEnumerable<(Guid Id, int Track, long Start, long? End)> placements, bool move)
    {
        ArgumentNullException.ThrowIfNull(source);
        var pending = placements.ToDictionary(p => p.Id);
        var copy = root.DeepClone();
        for (int t = 0; t < source.Tracks.Count; ++t)
        {
            var track = source.Tracks[t];
            for (int i = 0; i < track.Cues.Count; ++i)
            {
                if (!pending.Remove(track.Cues[i].Id, out var placement)) continue;
                var (_, targetTrack, start, end) = placement;
                var sourceTrack = source.root["tracks"]![t]!;
                var sourceCue = sourceTrack["cues"]![i]!;
                var cue = sourceCue.DeepClone();
                if (!move) cue["id"] = Guid.NewGuid().ToString();
                // Preserve the effective font and effects across differently styled tracks.
                if (sourceCue["style"] == null &&
                    targetTrack >= 0 && targetTrack < Tracks.Count &&
                    !JsonNode.DeepEquals(sourceTrack["style"], root["tracks"]![targetTrack]!["style"]))
                    cue["style"] = sourceTrack["style"]?.DeepClone();
                long duration = track.Cues[i].End - track.Cues[i].Start;
                ApplyOverwrite(copy, targetTrack, start, end ?? unchecked(start + duration), cue);
            }
        }
        if (pending.Count != 0) throw new ArgumentException("Missing caption", nameof(placements));
        return new(copy);
    }
}
