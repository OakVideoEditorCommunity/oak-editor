using System.Text.Json.Nodes;

namespace Quercus;

public sealed partial class Captions
{
    /// <summary>Move or trim a cue, replacing only the occupied part of the
    /// destination. Both edits occur in one immutable caption snapshot.</summary>
    public Captions OverwriteCue(Guid cueId, int targetTrack, long start, long end)
    {
        for (int t = 0; t < Tracks.Count; ++t)
        {
            var track = Tracks[t];
            for (int i = 0; i < track.Cues.Count; ++i)
            {
                if (track.Cues[i].Id != cueId) continue;
                if (track.Locked) throw new InvalidOperationException("Track locked");
                var copy = root.DeepClone();
                var source = copy["tracks"]![t]!;
                var cues = source["cues"]!.AsArray();
                var cue = cues[i]!;
                cues.RemoveAt(i);
                // Preserve the effective font and effects across differently styled
                // tracks. An inherited layout follows the destination's position.
                if (t != targetTrack && cue["style"] == null &&
                    !JsonNode.DeepEquals(source["style"], copy["tracks"]![targetTrack]!["style"]))
                    cue["style"] = source["style"]?.DeepClone();
                return OverwriteRange(copy, targetTrack, start, end, cue);
            }
        }
        throw new ArgumentException("Missing caption", nameof(cueId));
    }

    /// <summary>Explicit overwrite insertion. Ordinary insertion and file import
    /// retain their strict overlap policy.</summary>
    public Captions OverwriteInsert(int targetTrack, long start, long end, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Contains('\0')) throw new ArgumentException("Invalid caption text", nameof(text));
        var cue = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["text"] = text };
        return OverwriteRange(root.DeepClone(), targetTrack, start, end, cue);
    }

    /// <summary>Return a caption snapshot with the covered interval removed.</summary>
    private Captions OverwriteRange(JsonNode copy, int targetTrack, long start, long end, JsonNode cue)
    {
        ApplyOverwrite(copy, targetTrack, start, end, cue);
        return new(copy);
    }

    /// <summary>Trim or split existing cues around the replacement interval.</summary>
    private void ApplyOverwrite(JsonNode copy, int targetTrack, long start, long end, JsonNode cue)
    {
        if (Tracks[targetTrack].Locked) throw new InvalidOperationException("Track locked");
        if (start < 0 || end <= start || end > int.MaxValue) throw new ArgumentException("Invalid caption range");
        SetCueRange(cue, start, end);
        var cues = copy["tracks"]![targetTrack]!["cues"]!.AsArray();
        int first = 0, limit = cues.Count;
        while (first < limit)
        {
            int mid = first + (limit - first) / 2;
            if ((long)cues[mid]!["end"]! <= start) first = mid + 1;
            else limit = mid;
        }
        int past = first;
        while (past < cues.Count && (long)cues[past]!["start"]! < end) past++;
        if (past > first)
        {
            var left = cues[first]!;
            var right = cues[past - 1]!;
            long a = (long)left["start"]!, b = (long)right["end"]!;
            // On a split only the leading fragment retains the original UUID.
            if (a < start && end < b && first == past - 1)
            {
                right = left.DeepClone();
                right["id"] = Guid.NewGuid().ToString();
            }
            for (int i = past - 1; i >= first; i--) cues.RemoveAt(i);
            if (a < start)
            {
                SetCueRange(left, a, start);
                cues.Insert(first++, left);
            }
            if (end < b)
            {
                SetCueRange(right, end, b);
                cues.Insert(first, right);
            }
        }
        cues.Insert(first, cue);
    }

    // Quercus word times are relative to the cue. Preserve each word and
    // compress/expand its interval in frame units, reserving one frame per
    // remaining word. Refuse edits that would silently discard word timing.
    /// <summary>Retain cue-local timing when changing its visible interval.</summary>
    private static void SetCueRange(JsonNode cue, long start, long end)
    {
        if (cue["words"] is JsonArray { Count: > 0 } words)
        {
            long oldLength = (long)cue["end"]! - (long)cue["start"]!;
            long length = end - start;
            if (length < words.Count)
                throw new InvalidOperationException("Not enough frames for timed caption words");
            if (length != oldLength)
            {
                // Round scaled offsets using the old duration as the denominator.
                long Map(long offset) => (offset * length + oldLength / 2) / oldLength;
                long cursor = 0;
                for (int i = 0; i < words.Count; ++i)
                {
                    var word = words[i]!;
                    long latest = length - words.Count + i;
                    long from = Math.Clamp(Map((long)word["start"]!), cursor, latest);
                    cursor = Math.Clamp(Map((long)word["end"]!), from + 1, latest + 1);
                    word["start"] = from;
                    word["end"] = cursor;
                }
            }
        }
        cue["start"] = start;
        cue["end"] = end;
    }
}
