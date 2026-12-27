using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    // The same sequence frame grid, lock checks and undo commands as a timeline gesture.
    // No file or session argument is accepted. Placement is limited to existing bin items.
    /// <summary>Register clip editing operations with their argument schemas.</summary>
    private void RegisterClips()
    {
        // Build the argument object for a clip command.
        static string Schema(string properties, string required) =>
            "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{" + properties +
            "},\"required\":[" + required + "]}";
        // Add a required clip ID to the schema shared by single-clip editing commands.
        void Clip(string name, string description, string extra, string required, Func<JsonObject, JsonObject> edit) =>
            Register(name, description, Schema("\"clip\":{\"type\":\"string\"}," + extra, "\"clip\"" + required), true, edit);

        const string range = """
            "footage":{"type":"string"},"start":{"type":"number","minimum":0},"end":{"type":"number","minimum":0},"media_in":{"type":"number","minimum":0},"track_index":{"type":"integer","minimum":0},
            """;
        const string required = "\"footage\",\"start\",\"end\"";
        Register("clip_place", "Overwrite one lane with bin footage. Timeline [start,end) and media_in in seconds. Default video, track_index 0, media_in 0. " +
            "A still image accepts any legal [start,end) regardless of its default duration in media_list; place it once and use clip_trim to extend or shorten, never repeat it to build length.",
            Schema(range + "\"kind\":{\"type\":\"string\",\"enum\":[\"video\",\"audio\"]}", required), true,
            args => ClipPlace(args, false));
        Register("clip_place_linked", "Overwrite linked video and audio with bin footage. Timeline [start,end) and media_in in seconds. Video track_index and audio_index default to 0. Stills have no audio; for a still use clip_place once and clip_trim to adjust length.",
            Schema(range + "\"audio_index\":{\"type\":\"integer\",\"minimum\":0}", required), true,
            args => ClipPlace(args, true));
        Clip("clip_move", "Move linked clips to start in seconds, overwriting overlaps. Optional destination track ID for the selected kind.",
            """ "start":{"type":"number","minimum":0},"track":{"type":"string"}""", ",\"start\"", args =>
            {
                var id = Id(args, "clip");
                var ids = document.LinkedSelection(sequence.Id, [id]);
                var plan = document.PlanMove(sequence.Id, ids);
                long delta = Frame(args, "start") - plan.Moving.Single(b => b.Id == id).Start;
                ClipMove.Transfer? lane = args.ContainsKey("track") ? new(id, Id(args, "track")) : null;
                if (plan.Preview(delta, 0, 0, lane) != delta) throw new InvalidOperationException("Invalid destination");
                if (delta != 0 || lane != null) document.Move(plan, delta, lane);
                return ClipResult(ids);
            });
        Clip("clip_trim", "Trim one linked edge at a time. Supply start or end (exclusive) in timeline seconds. A still clip can be lengthened or shortened within legal timeline and neighbor bounds; use it to adjust one still instead of placing the image repeatedly.",
            """ "start":{"type":"number","minimum":0},"end":{"type":"number","minimum":0}""", "", args =>
            {
                bool head = args.ContainsKey("start");
                if (head == args.ContainsKey("end")) throw new ArgumentException("Specify exactly one edge");
                var plan = document.PlanTrim(sequence.Id, Id(args, "clip"), head);
                long frame = Frame(args, head ? "start" : "end");
                if (frame < plan.Earliest || frame > plan.Latest) throw new ArgumentException("Trim exceeds source or neighbor");
                if (frame != plan.Original) document.Trim(plan, frame);
                return ClipResult(plan.Moving.Select(b => b.Id));
            });
        Clip("clip_split", "Split a clip and linked partners at an interior time in seconds. Returns left and right clip IDs.",
            """ "time":{"type":"number","minimum":0}""", ",\"time\"", ClipSplit);
        Clip("clip_delete", "Remove a clip and linked partners from the timeline only. Set ripple to close the gap.",
            """ "ripple":{"type":"boolean"}""", "", args =>
            {
                var ids = document.LinkedSelection(sequence.Id, [Id(args, "clip")]);
                document.DeleteClips(sequence.Id, ids, args["ripple"]?.GetValue<bool>() ?? false);
                return ClipResult(ids);
            });
        Clip("clip_set", "Enable or disable only this timeline clip.",
            """ "enabled":{"type":"boolean"}""", ",\"enabled\"", args =>
            {
                var id = Id(args, "clip");
                bool enabled = args["enabled"]!.GetValue<bool>();
                if (ClipBlock(id).Enabled != enabled) document.EditClips(sequence.Id, [id], ClipAction.ToggleEnabled);
                return ClipResult([id]);
            });
        Clip("clip_slide", "Slide linked clips to start in seconds, trimming neighbors.",
            """ "start":{"type":"number","minimum":0}""", ",\"start\"", args => ClipPrecision(args, false));
        Clip("clip_slip", "Shift the linked source window to media_in seconds, keeping timeline placement.",
            """ "media_in":{"type":"number","minimum":0}""", ",\"media_in\"", args => ClipPrecision(args, true));
        Register("clip_speed", "Set linked clip speed multiplier. 2 is double speed.",
            Schema(""" "clips":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":64},"speed":{"type":"number","minimum":0.01,"maximum":100}""", "\"clips\",\"speed\""),
            true, args =>
            {
                if (args["clips"] is not JsonArray { Count: > 0 and <= 64 } list) throw new ArgumentException("Missing clips");
                double speed = Number(args["speed"]!);
                if (!double.IsFinite(speed) || speed is < .01 or > 100) throw new ArgumentException("Invalid speed");
                var ids = document.LinkedSelection(sequence.Id, list.Select(v => Id(new JsonObject { ["clip"] = v?.DeepClone() }, "clip")));
                document.ClipCommand(sequence.Id, ids, EditOperation.SetClipsSpeed, speed: speed);
                return ClipResult(ids);
            });
        Register("transition_add", "Transition between adjacent video clips. Omit previous or next for a head or tail. Half is seconds per occupied side.",
            Schema(""" "previous":{"type":"string"},"next":{"type":"string"},"half":{"type":"number","exclusiveMinimum":0,"maximum":30},"style":{"type":"string","enum":["CrossDissolve","Fade","Wipe","Slide","DipToWhite","Iris","Push","Zoom"]}""", "\"half\""),
            true, args =>
            {
                ulong previous = args.ContainsKey("previous") ? ClipBlock(Id(args, "previous")).Id : 0;
                ulong next = args.ContainsKey("next") ? ClipBlock(Id(args, "next")).Id : 0;
                var frames = Frame(args, "half");
                if (frames < 1 || Number(args["half"]!) > 30) throw new ArgumentException("Invalid width");
                var width = new Rational(checked(frames * sequence.FrameRate.Denominator), sequence.FrameRate.Numerator);
                var style = args["style"]?.GetValue<string>() ?? nameof(TransitionStyle.CrossDissolve);
                if (!Enum.GetNames<TransitionStyle>().Contains(style)) throw new ArgumentException("Invalid style");
                var id = document.AddTransition(sequence.Id, previous, next, width, Enum.Parse<TransitionStyle>(style));
                return new JsonObject { ["transition"] = id.ToString(CultureInfo.InvariantCulture) };
            });
        Register("transition_remove", "Remove a video transition without moving clips.",
            Schema(""" "transition":{"type":"string"}""", "\"transition\""), true, args =>
            {
                document.EditTransition(sequence.Id, Id(args, "transition"), null);
                return new JsonObject { ["ok"] = true };
            });
        Register("adjustment_add", "Create a top video adjustment layer. Apply effects to the returned clip. Start and end in seconds.",
            Schema(""" "start":{"type":"number","minimum":0},"end":{"type":"number","exclusiveMinimum":0}""", "\"start\",\"end\""), true, args =>
            {
                long start = Frame(args, "start"), end = Frame(args, "end");
                if (start >= end) throw new ArgumentException("Empty adjustment");
                var prior = document.Tracks(sequence.Id).SelectMany(t => t.Blocks).Select(b => b.Id).ToHashSet();
                document.PlaceGenerator(sequence.Id, null, start, end, VideoGenerator.Adjustment);
                var layer = document.Tracks(sequence.Id).SelectMany(t => t.Blocks).Single(b => b.IsAdjustment && !prior.Contains(b.Id));
                return new JsonObject { ["clip"] = layer.Id.ToString(CultureInfo.InvariantCulture) };
            });
    }

    /// <summary>Resolve exactly one editable media block on an unlocked non-caption track.</summary>
    private TimelineBlock ClipBlock(ulong id) => document.Tracks(sequence.Id)
        .Where(t => !t.Locked && t.Media != TrackMedia.Subtitle).SelectMany(t => t.Blocks)
        .Single(b => b.IsClip && b.Id == id);

    /// <summary>Move the source window or timeline position of the linked selection using a common
    /// origin.</summary>
    private JsonObject ClipPrecision(JsonObject args, bool slip)
    {
        var block = ClipBlock(Id(args, "clip"));
        var ids = document.LinkedSelection(sequence.Id, [block.Id]);
        long origin = FrameTime.Count(slip ? block.MediaIn : block.Start, sequence.FrameRate);
        long delta = Frame(args, slip ? "media_in" : "start") - origin;
        if (delta != 0) document.PrecisionEdit(sequence.Id, block.Id, slip ? PrecisionTool.Slip : PrecisionTool.Slide, false, delta);
        return ClipResult(ids);
    }

    /// <summary>Split at the requested timeline boundary through the document edit path.</summary>
    private JsonObject ClipSplit(JsonObject args)
    {
        var tracks = document.Tracks(sequence.Id);
        var ids = document.LinkedSelection(sequence.Id, [Id(args, "clip")]).ToHashSet();
        long frame = Frame(args, "time");
        var point = new Rational(checked(frame * sequence.FrameRate.Denominator), sequence.FrameRate.Numerator);
        var targets = tracks.Where(t => t.Blocks.Any(b => ids.Contains(b.Id))).Select(t => t.Id).ToHashSet();
        // Never split an unrelated clip on a linked partner's lane.
        if (!ids.SetEquals(EditorSession.TargetClips(tracks, targets, point)))
            throw new ArgumentException("Time must be inside all linked clips");
        document.Split(sequence.Id, targets, frame);
        var right = ClipStarts(targets, frame);
        var result = ClipResult(ids.Concat(right));
        result["right"] = ClipIds(right);
        return result;
    }

    /// <summary>Place media using the requested range so stills can cover a long interval in one
    /// clip.</summary>
    private JsonObject ClipPlace(JsonObject args, bool linked)
    {
        var tracks = document.Tracks(sequence.Id);
        // Resolve the destination lane for the requested media kind.
        ulong Lane(TrackMedia type, string key) => tracks.Single(t => t.Media == type && !t.Locked &&
            t.Index == (args[key] is { } index ? checked((int)Number(index)) : 0)).Id;
        string kind = args["kind"]?.GetValue<string>() ?? "video";
        if (kind is not ("video" or "audio")) throw new ArgumentException("Invalid kind");
        ulong? video = linked || kind == "video" ? Lane(TrackMedia.Video, "track_index") : null;
        ulong? audio = linked || kind == "audio" ? Lane(TrackMedia.Audio, linked ? "audio_index" : "track_index") : null;
        var source = document.Sources.Single(s => s.Id == Id(args, "footage"));
        long first = Frame(args, "start"), end = Frame(args, "end");
        if (end <= first) throw new ArgumentException("Empty range");
        document.EditSource(sequence, source, video, audio, first, end - first,
            args.ContainsKey("media_in") ? Frame(args, "media_in") : 0, false);
        return ClipResult(ClipStarts(tracks.Where(t => t.Id == video || t.Id == audio).Select(t => t.Id).ToHashSet(), first));
    }

    /// <summary>Find resulting clip IDs by exact start frame on the affected lanes.</summary>
    private ulong[] ClipStarts(HashSet<ulong> lanes, long frame) => document.Tracks(sequence.Id)
        .Where(t => lanes.Contains(t.Id)).SelectMany(t => t.Blocks)
        .Where(b => b.IsClip && FrameTime.Count(b.Start, sequence.FrameRate) == frame).Select(b => b.Id).ToArray();

    /// <summary>Serialize clip IDs as decimal strings to preserve all 64 bits.</summary>
    private static JsonArray ClipIds(IEnumerable<ulong> ids)
    {
        var result = new JsonArray();
        foreach (ulong id in ids) result.Add((JsonNode)id.ToString(CultureInfo.InvariantCulture));
        return result;
    }

    /// <summary>Describe the affected timeline clips for subsequent tool calls.</summary>
    private static JsonObject ClipResult(IEnumerable<ulong> ids) => new() { ["ok"] = true, ["clips"] = ClipIds(ids) };
}
