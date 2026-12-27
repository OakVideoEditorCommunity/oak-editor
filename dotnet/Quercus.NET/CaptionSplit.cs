using System.Text.Json.Nodes;

namespace Quercus;

public sealed partial class Captions
{
    /// <summary>Delete a caption interval with optional closure of the removed time.</summary>
    public Captions DeleteRange(IReadOnlySet<int> tracks, long start, long end, bool ripple)
    {
        if (start < 0 || end <= start) throw new ArgumentOutOfRangeException(nameof(start));
        var pieces = SplitAt(tracks, start).SplitAt(tracks, end);
        var editable = tracks.Where(i => !Tracks[i].Locked).SelectMany(i => pieces.Tracks[i].Cues).ToArray();
        var inside = editable.Where(c => c.Start >= start && c.End <= end).Select(c => c.Id).ToArray();
        if (inside.Length > 0) pieces = pieces.RemoveCues(inside);
        if (!ripple) return pieces;
        var tail = editable.Where(c => c.Start >= end).Select(c => c.Id).ToHashSet();
        return tail.Count == 0 ? pieces : pieces.MoveCues(tail, start - end, 0);
    }

    /// <summary>Divide captions spanning a cut without splitting cues that only touch it.</summary>
    public Captions SplitAt(IEnumerable<int> tracks, long frame)
    {
        JsonNode? copy = null;
        foreach (int index in tracks.Distinct())
        {
            var track = Tracks[index];
            if (track.Locked) continue;
            var hit = track.Cues.FirstOrDefault(c => c.Start < frame && frame < c.End);
            if (hit == null) continue;
            copy ??= root.DeepClone();
            var cues = copy["tracks"]![index]!["cues"]!.AsArray();
            int i = CueIndex(track, hit.Id);
            var left = cues[i]!;
            var right = left.DeepClone();
            left["end"] = frame;
            right["id"] = Guid.NewGuid().ToString();
            right["start"] = frame;
            // Timed words are relative to each cue. Intersect each interval
            // with both halves before shifting the right half back to zero.
            if (left["words"] is JsonArray words)
            {
                var tail = new JsonArray();
                long cut = frame - hit.Start;
                foreach (var word in words)
                {
                    if ((long)word!["end"]! <= cut) continue;
                    var part = word.DeepClone();
                    part["start"] = Math.Max(0L, (long)word["start"]! - cut);
                    part["end"] = (long)word["end"]! - cut;
                    tail.Add(part);
                }
                for (int j = words.Count - 1; j >= 0; j--)
                    if ((long)words[j]!["start"]! >= cut) words.RemoveAt(j);
                    else if ((long)words[j]!["end"]! > cut) words[j]!["end"] = cut;
                right["words"] = tail;
            }
            cues.Insert(i + 1, right);
        }
        return copy == null ? this : new(copy);
    }
}
