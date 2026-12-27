using System.Text.Json.Nodes;

namespace Quercus;

public readonly record struct CaptionLayout(int Alignment, double X, double Y, double Width, double MarginX, double MarginY)
{
    /// <summary>Check normalized placement and alignment before changing the caption document.</summary>
    internal void Validate()
    {
        if ((uint)Alignment > 2 || X is not (>= -1 and <= 1) || Y is not (>= -1 and <= 1) ||
            Width is not (> 0 and <= 1) || MarginX is not (>= 0 and < .5) || MarginY is not (>= 0 and < .5))
            throw new ArgumentOutOfRangeException(nameof(CaptionLayout));
    }
}

public sealed record CaptionCue(Guid Id, long Start, long End, string Text);
public sealed record CaptionTrack(Guid Id, string Name, string Language, bool Visible, bool Locked,
    int Anchor, IReadOnlyList<CaptionCue> Cues);

/// <summary>Immutable snapshot of captions_v1. Edits retain native styling, metadata,
/// and per-cue overrides. Times are sequence frames with an exclusive end.</summary>
public sealed partial class Captions
{
    private readonly JsonNode root;
    public IReadOnlyList<CaptionTrack> Tracks { get; }
    /// <summary>Compare the complete stored JSON so unexposed fields participate in change
    /// detection.</summary>
    public bool ContentEquals(Captions other) => JsonNode.DeepEquals(root, other.root);
    /// <summary>Encode the current document as UTF-8 for the native caption API.</summary>
    internal byte[] Encode() => System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
    /// <summary>Keep document metadata while removing the track payload from a copy.</summary>
    internal byte[] EncodeWithoutTracks()
    {
        var document = root.DeepClone();
        document["tracks"] = new JsonArray();
        return System.Text.Encoding.UTF8.GetBytes(document.ToJsonString());
    }

    /// <summary>Parse a complete UTF-8 snapshot before exposing typed caption tracks.</summary>
    internal static Captions Decode(ReadOnlySpan<byte> bytes) =>
        new(JsonNode.Parse(bytes) ?? throw new InvalidDataException("Empty caption document"));

    /// <summary>Build typed tracks while retaining the original JSON for lossless edits.</summary>
    private Captions(JsonNode root)
    {
        this.root = root;
        var tracks = new List<CaptionTrack>();
        foreach (var t in root["tracks"]!.AsArray())
        {
            var cues = new List<CaptionCue>();
            foreach (var c in t!["cues"]!.AsArray())
                cues.Add(new(Guid.Parse((string)c!["id"]!), (long)c["start"]!, (long)c["end"]!, (string)c["text"]!));
            tracks.Add(new(Guid.Parse((string)t["id"]!), (string)t["name"]!, (string)t["language"]!,
                (bool)t["visible"]!, (bool)t["locked"]!, (int)t["layout"]!["anchor"]!, cues.AsReadOnly()));
        }
        Tracks = tracks.AsReadOnly();
    }

    /// <summary>Append a language-tagged caption track with a default bottom-center anchor.</summary>
    public Captions AddTrack(string name, string language = "und", int anchor = 7)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        if (name.Contains('\0') || language.Split('-').Any(token =>
            token.Length is < 1 or > 8 || !token.All(char.IsAsciiLetterOrDigit)))
            throw new ArgumentException("Invalid caption track name or language");
        CheckAnchor(anchor);
        var copy = root.DeepClone();
        copy["tracks"]!.AsArray().Add((JsonNode)new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["name"] = name, ["language"] = language,
            ["visible"] = true, ["locked"] = false, ["style"] = new JsonObject(), ["cues"] = new JsonArray(),
            ["layout"] = new JsonObject
            {
                ["anchor"] = anchor, ["align"] = 1, ["x"] = 0, ["y"] = 0, ["width"] = .9,
                ["margin_x"] = .05, ["margin_y"] = .05
            }
        });
        return new(copy);
    }

    /// <summary>Build an ordered transcript track in a single snapshot, without
    /// cloning the entire project caption tree for each spoken phrase.</summary>
    public Captions AddTranscript(string name, string language, IEnumerable<(long Start, long End, string Text)> lines)
    {
        var snapshot = AddTrack(name, language);
        var cues = snapshot.root["tracks"]![Tracks.Count]!["cues"]!.AsArray();
        long previous = 0;
        foreach (var (start, end, text) in lines)
        {
            ValidateCue(start, end, text);
            if (start < previous) throw new InvalidOperationException("Overlapping transcript segments");
            cues.Add((JsonNode)new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["start"] = start,
                ["end"] = end, ["text"] = text });
            previous = end;
        }
        if (cues.Count == 0) throw new ArgumentException("Empty transcript");
        return new(snapshot.root);
    }

    /// <summary>Restrict anchors to the nine cells of the alignment grid.</summary>
    private static void CheckAnchor(int anchor)
    {
        if ((uint)anchor > 8) throw new ArgumentOutOfRangeException(nameof(anchor));
    }

    /// <summary>Read normalized layout fields for the selected track.</summary>
    public CaptionLayout Layout(int index)
    {
        var layout = root["tracks"]![index]!["layout"]!;
        // Accept both integral and floating-point JSON representations.
        double Number(string key) => layout[key]!.AsValue().TryGetValue<double>(out var d) ? d : (int)layout[key]!;
        return new((int)layout["align"]!, Number("x"), Number("y"), Number("width"), Number("margin_x"), Number("margin_y"));
    }

    /// <summary>Change the anchor and layout in one snapshot.</summary>
    public Captions Position(int index, int anchor, CaptionLayout position)
    {
        CheckAnchor(anchor);
        position.Validate();
        if (Tracks[index].Locked) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        var layout = copy["tracks"]![index]!["layout"]!;
        layout["anchor"] = anchor;
        layout["align"] = position.Alignment;
        layout["x"] = position.X;
        layout["y"] = position.Y;
        layout["width"] = position.Width;
        layout["margin_x"] = position.MarginX;
        layout["margin_y"] = position.MarginY;
        return new(copy);
    }

    /// <summary>Update track visibility, locking and anchor without rewriting its cues.</summary>
    public Captions Configure(int index, bool visible, bool locked, int anchor)
    {
        CheckAnchor(anchor);
        var current = Tracks[index];
        if (current.Locked && current.Anchor != anchor) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        var track = copy["tracks"]![index]!;
        track["visible"] = visible;
        track["locked"] = locked;
        track["layout"]!["anchor"] = anchor;
        return new(copy);
    }

    /// <summary>Reject deletion of a locked caption track.</summary>
    public Captions RemoveTrack(int index)
    {
        if (Tracks[index].Locked) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        copy["tracks"]!.AsArray().RemoveAt(index);
        return new Captions(copy);
    }

    /// <summary>Create a cue over the requested frame interval.</summary>
    public Captions Insert(int index, long start, long end, string text) => Write(index, null, start, end, text);

    /// <summary>Retain cue identity while replacing its timing and text.</summary>
    public Captions Revise(int index, Guid id, long start, long end, string text) =>
        Write(index, id, start, end, text);

    // Clone only once, even when selecting an entire subtitle reel.
    /// <summary>Remove the requested cue IDs across tracks as one snapshot edit.</summary>
    public Captions RemoveCues(IEnumerable<Guid> ids)
    {
        var remaining = ids.ToHashSet();
        var copy = root.DeepClone();
        for (int i = 0; i < Tracks.Count; i++)
        {
            var track = Tracks[i];
            var cues = copy["tracks"]![i]!["cues"]!.AsArray();
            for (int j = track.Cues.Count - 1; j >= 0; j--)
            {
                if (!remaining.Remove(track.Cues[j].Id)) continue;
                if (track.Locked) throw new InvalidOperationException("Track locked");
                cues.RemoveAt(j);
            }
        }
        if (remaining.Count != 0) throw new InvalidOperationException("Missing caption");
        return new(copy);
    }

    /// <summary>Delete one cue by persistent ID from an unlocked track.</summary>
    public Captions Remove(int index, Guid id)
    {
        var track = Tracks[index];
        if (track.Locked) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        copy["tracks"]![index]!["cues"]!.AsArray().RemoveAt(CueIndex(track, id));
        return new(copy);
    }

    /// <summary>Resolve a cue by ID rather than a possibly stale row number.</summary>
    private static int CueIndex(CaptionTrack track, Guid id)
    {
        for (int i = 0; i < track.Cues.Count; i++)
            if (track.Cues[i].Id == id) return i;
        throw new ArgumentException("Missing caption", nameof(id));
    }

    /// <summary>Require usable text and a positive frame interval.</summary>
    private static void ValidateCue(long start, long end, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Contains('\0')) throw new ArgumentException("Invalid caption text");
        if (start < 0 || end <= start || end > int.MaxValue) throw new ArgumentException("Invalid caption range");
    }

    /// <summary>Share overlap handling between insertion and revision of a cue.</summary>
    private Captions Write(int index, Guid? id, long start, long end, string text)
    {
        ValidateCue(start, end, text);
        var track = Tracks[index];
        if (track.Locked) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        var cues = copy["tracks"]![index]!["cues"]!.AsArray();
        JsonNode cue;
        if (id.HasValue)
        {
            int old = CueIndex(track, id.Value);
            cue = cues[old]!;
            var previous = track.Cues[old];
            bool timed = cue["words"] is JsonArray { Count: > 0 };
            if ((text != previous.Text && (timed || cue["spans"] is JsonArray { Count: > 0 })) ||
                (timed && (start != previous.Start || end != previous.End)))
                throw new InvalidOperationException("Cannot change timed words or styled text without remapping");
            cues.RemoveAt(old);
        }
        else cue = new JsonObject { ["id"] = Guid.NewGuid().ToString() };
        int position = 0;
        while (position < cues.Count && (long)cues[position]!["end"]! <= start) position++;
        if (position < cues.Count && (long)cues[position]!["start"]! < end)
            throw new InvalidOperationException("Overlapping captions on the same track");
        cue["start"] = start;
        cue["end"] = end;
        cue["text"] = text;
        cues.Insert(position, cue);
        return new(copy);
    }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Read the sequence’s serialized captions into an independent managed snapshot.</summary>
    public Captions ReadCaptions(ulong sequence)
    {
        CheckAccess();
        int length = Native.editor_captions_v1(session, sequence, null, 0);
        if (length <= 0) throw new InvalidDataException("Cannot read caption tracks");
        byte[] data = new byte[checked(length + 1)];
        fixed (byte* p = data)
            if (Native.editor_captions_v1(session, sequence, p, (nuint)data.Length) != length)
                throw new InvalidDataException("Captions changed during read");
        return Captions.Decode(data.AsSpan(0, length));
    }

    /// <summary>Compare the expected snapshot with live captions before publishing the
    /// replacement.</summary>
    public void ReplaceCaptions(ulong sequence, Captions before, Captions after)
    {
        CheckAccess();
        var old = before.Encode();
        var next = after.Encode();
        fixed (byte* a = old, b = next)
            if (Native.editor_replace_captions_v1(session, sequence, a, (nuint)old.Length, b, (nuint)next.Length) == 0)
                throw new InvalidOperationException("Invalid or stale captions");
    }
}
