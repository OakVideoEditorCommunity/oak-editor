using System.Text.Json.Nodes;

namespace Quercus;

public sealed partial class Captions
{
    // Clone each existing cue once, preserving unknown extension fields and
    // word timing. Rebuilding the entire document per title is quadratic.
    /// <summary>Merge converted title data into the selected editable caption track.</summary>
    internal Captions MergeTitles(int index, JsonArray items)
    {
        if (Tracks[index].Locked) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        var cues = copy["tracks"]![index]!["cues"]!.AsArray();
        foreach (var row in items)
            cues.Add((JsonNode)new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["start"] = (long)row!["start"]!,
                ["end"] = (long)row["end"]!, ["text"] = (string)row["text"]! });
        var sorted = cues.OrderBy(c => (long)c!["start"]!).ToArray();
        cues.Clear();
        long previous = 0;
        foreach (var cue in sorted)
        {
            long start = (long)cue!["start"]!, end = (long)cue["end"]!;
            if (start < previous || end <= start) throw new InvalidOperationException("Overlapping or invalid captions");
            cues.Add(cue);
            previous = end;
        }
        return new(copy);
    }
}

public sealed unsafe partial class EditorSession
{
    // Keep the whole snapshot, including style fields, for Quercus to revalidate
    // under the project lock before disabling any of the original clips.
    /// <summary>Capture title content and timing before removing the original clips.</summary>
    private JsonArray TitleSnapshots(ulong sequence, IEnumerable<ulong> clips)
    {
        CheckAccess();
        var items = new JsonArray();
        foreach (var id in clips.Distinct())
        {
            int size = Native.editor_legacy_text_v1(session, sequence, id, null, 0);
            if (size <= 0) throw new InvalidOperationException($"#{id}: expected visible, unlocked static text without effects");
            byte[] data = new byte[checked(size + 1)];
            fixed (byte* p = data)
                if (Native.editor_legacy_text_v1(session, sequence, id, p, (nuint)data.Length) != size)
                    throw new InvalidDataException("Text changed during read");
            var row = JsonNode.Parse(data.AsSpan(0, size))!.AsArray().Single()!;
            items.Add(row.DeepClone());
        }
        if (items.Count == 0) throw new ArgumentException("Select text clips");
        return items;
    }

    /// <summary>Validate before recording a change. Invoke the returned commit on the editor thread.</summary>
    public Action PrepareTitleConversion(ulong sequence, IEnumerable<ulong> clips, Guid? track, string language)
    {
        var items = TitleSnapshots(sequence, clips);
        var before = ReadCaptions(sequence);
        var after = track.HasValue ? before : before.AddTrack("Captions", language);
        int index = track.HasValue ? Enumerable.Range(0, before.Tracks.Count)
            .Single(i => before.Tracks[i].Id == track) : before.Tracks.Count;
        after = after.MergeTitles(index, items);
        var old = before.Encode();
        var next = after.Encode();
        var source = System.Text.Encoding.UTF8.GetBytes(items.ToJsonString());
        return () => CommitTitles(sequence, old, next, source);
    }

    /// <summary>Submit original captions, replacement and title evidence in a single conversion
    /// command.</summary>
    private void CommitTitles(ulong sequence, byte[] old, byte[] next, byte[] source)
    {
        CheckAccess();
        fixed (byte* a = old, b = next, c = source)
            if (Native.editor_convert_text_v1(session, sequence, a, (nuint)old.Length,
                b, (nuint)next.Length, c, (nuint)source.Length) == 0)
                throw new InvalidOperationException("Invalid captions or source selection changed");
    }
}
