using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    // Only export structural changes. Keep filenames, paths and cue text local.
    // One snapshot per changed revision, regardless of the number of reads.
    private sealed record EditSnapshot(long Position, IReadOnlyList<TimelineTrack> Tracks, Captions Captions,
        IReadOnlyList<(Rational Time, string Label)> Markers);
    /// <summary>Capture the live edit baseline used to identify changes during a tool round.</summary>
    private EditSnapshot Snapshot() => new(EditHistory.Position, document.Tracks(sequence.Id), document.ReadCaptions(sequence.Id), document.Markers(sequence.Id));
    private EditSnapshot previous;
    private bool uncertainWrite;

    /// <summary>Resolve the current sequence rather than reusing an outdated timeline snapshot.</summary>
    private Sequence LiveSequence()
    {
        if (current())
            foreach (var live in document.Sequences)
                if (live.Id == sequence.Id) return live;
        throw new InvalidOperationException("Active project or sequence is no longer available");
    }

    // Only the conversation loop can advance the revision. A direct tool
    // invocation must never silently authorize a plan built on stale data.
    /// <summary>Describe differences from the previous baseline for the assistant’s next request.</summary>
    internal string? UserChanges()
    {
        var live = LiveSequence();
        if (uncertainWrite) throw new InvalidOperationException("Unconfirmed edit. Check the timeline before continuing.");
        if (revision == document.Revision && sequence.Equals(live)) return null;
        var now = Snapshot();
        var changes = new JsonArray();
        int count = 0;
        // Append a change to the report while respecting its size bound.
        void Add(string kind, string id, string detail = "")
        {
            if (++count <= 48) changes.Add((JsonNode)new JsonObject
                { ["kind"] = kind, ["id"] = id, ["detail"] = detail });
        }
        // Keep sequence identifiers exact in the change description.
        static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
        // Preserve the rational position of edits reported to the model.
        static string Time(Rational t) => FormattableString.Invariant($"{t.Numerator}/{t.Denominator}s");
        if (!sequence.Equals(live))
            Add("sequence_settings", Id(live.Id), FormattableString.Invariant($"{live.Width}x{live.Height} {live.FrameRate.Numerator}/{live.FrameRate.Denominator} fps"));

        // Capture the timeline layout used to detect external edits.
        static Dictionary<string,string> Layout(EditSnapshot state)
        {
            var layout = new Dictionary<string,string>();
            foreach (var track in state.Tracks)
            {
                string lane = Id(track.Id);
                layout["track:" + lane] = FormattableString.Invariant($"{track.Media} index={track.Index} locked={track.Locked} muted={track.Muted} solo={track.Solo}");
                foreach (var b in track.Blocks)
                {
                    if (!b.IsClip && b.Transition == null) continue;
                    layout[(b.IsClip ? "clip:" : "transition:") + Id(b.Id)] =
                        $"track={lane} {Time(b.Start)}..{Time(b.End)} in={Time(b.MediaIn)} enabled={b.Enabled} source={b.FootageId?.ToString(CultureInfo.InvariantCulture)} {b.Transition?.Style}";
                }
            }
            foreach (var track in state.Captions.Tracks)
            {
                layout["caption_track:" + track.Id] = $"visible={track.Visible} locked={track.Locked}";
                foreach (var cue in track.Cues)
                    layout["caption:" + cue.Id] = FormattableString.Invariant($"track={track.Id} frames={cue.Start}..{cue.End}");
            }
            return layout;
        }
        if (!previous.Markers.SequenceEqual(now.Markers))
            Add("markers_changed", Id(live.Id), $"{previous.Markers.Count} -> {now.Markers.Count}");
        var before = Layout(previous);
        var after = Layout(now);
        foreach (string key in before.Keys.Union(after.Keys))
        {
            string? from = before.GetValueOrDefault(key), to = after.GetValueOrDefault(key);
            if (from == to) continue;
            int split = key.IndexOf(':');
            Add(key[..split] + (from == null ? "_added" : to == null ? "_removed" : "_changed"),
                key[(split + 1)..], from == null ? to! : to == null ? from : $"{from} -> {to}");
        }

        var oldCues = previous.Captions.Tracks.SelectMany(t => t.Cues).ToDictionary(c => c.Id);
        foreach (var cue in now.Captions.Tracks.SelectMany(t => t.Cues))
            if (oldCues.TryGetValue(cue.Id, out var old) && old.Text != cue.Text)
                Add("caption_text_changed", cue.Id.ToString());

        // History labels describe edits that don't move blocks (e.g. an effect
        // parameter). An unchanged cursor can also mean undo + replacement.
        var actions = new JsonArray();
        for (long i = Math.Max(previous.Position, now.Position - 8); i < now.Position; i++)
        {
            string label = EditHistory.Name(i);
            if (label.Length <= 96 && !label.Contains('/') && !label.Contains('\\')) actions.Add((JsonNode)label);
        }
        if (count == 0) Add("project_content_changed", Id(live.Id), "Refresh state. Exact details unavailable.");
        var notice = new JsonObject
        {
            ["event"] = "user_edit", ["sequence"] = Id(live.Id), ["revision"] = document.Revision,
            ["history_delta"] = now.Position - previous.Position, ["actions"] = actions,
            ["changes"] = changes, ["omitted"] = Math.Max(0, count - changes.Count)
        };
        undoable.Clear();
        previous = now;
        sequence = live;
        revision = document.Revision;
        return notice.ToJsonString();
    }
}
