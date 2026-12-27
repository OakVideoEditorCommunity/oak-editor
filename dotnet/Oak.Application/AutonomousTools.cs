using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

/// <summary>A validated source and frame on its native time grid.</summary>
public readonly record struct AssistantPreview(ulong Viewer, long Index, Rational Rate, int Width, int Height)
{
    public int BatchSize { get; init; } = 1;
    public int? RequestBudgetMiB { get; init; }
}

/// <summary>A short-lived capability for one prompt, bound to one live sequence.
/// No open/save, shell, export, or path-based import tools are exposed.</summary>
public sealed partial class AutonomousTools
{
    private readonly ProjectDocument document;
    private Sequence sequence;
    private readonly bool media, nodes;
    private readonly Func<bool> current;
    private readonly Action<Action> apply;
    private readonly Dictionary<string, Tool> tools = new();
    private sealed record Tool(string Description, JsonObject Schema, bool Writes, Func<JsonObject, JsonObject> Run);
    private long revision;
    private readonly Stack<long> undoable = new();
    /// <summary>Reuse this registry only while its media and effect visibility match the current
    /// grants.</summary>
    internal bool Matches(bool shareMedia, bool shareNodes) => media == shareMedia && nodes == shareNodes;
    public int Applied { get; private set; }
    internal ulong SequenceId => sequence.Id;
    public event Action<string>? Edited;

    /// <summary>Bind editing tools to the current document and sequence.</summary>
    public AutonomousTools(ProjectDocument document, Sequence sequence, bool media, bool nodes,
        Func<bool>? current = null, Action<Action>? apply = null)
    {
        this.document = document;
        this.sequence = sequence;
        this.media = media;
        this.nodes = nodes;
        this.current = current ?? (() => true);
        this.apply = apply ?? (action => action());
        revision = document.Revision;
        previous = Snapshot();
        RegisterTimeline();
        RegisterBin();
        RegisterClips();
        RegisterTitles();
        RegisterEffects();
        RegisterCompositions();
        RegisterSound();
    }

    /// <summary>Associate one advertised tool with its execution callback.</summary>
    private void Register(string name, string description, string schema, bool writes, Func<JsonObject, JsonObject> run) =>
        tools.Add(name, new(description, JsonNode.Parse(schema)!.AsObject(), writes, run));

    /// <summary>Return the function descriptions for the current tool registry.</summary>
    public JsonArray OpenAITools()
    {
        var result = new JsonArray();
        foreach (var (name, tool) in tools)
            result.Add((JsonNode)new JsonObject { ["type"] = "function", ["function"] = new JsonObject
            {
                ["name"] = name, ["description"] = tool.Description, ["parameters"] = tool.Schema.DeepClone()
            }});
        return result;
    }

    /// <summary>Verify the edit target still belongs to the active document.</summary>
    public void CheckCurrent()
    {
        if (!LiveSequence().Equals(sequence) || revision != document.Revision || uncertainWrite)
            throw new InvalidOperationException("Sequence changed during editing");
    }

    /// <summary>Dispatch a named call using its declared argument contract.</summary>
    public JsonObject Call(string name, JsonObject args)
    {
        CheckCurrent();
        if (!tools.TryGetValue(name, out var tool)) throw new InvalidDataException("Tool unavailable");
        Validate(tool.Schema, args);
        if (!tool.Writes) return tool.Run(args);
        return Write(name, () => tool.Run(args));
    }

    /// <summary>Check the revision inside the edit callback and retain undo ownership only for a single new
    /// history entry.</summary>
    private JsonObject Write(string name, Func<JsonObject> edit)
    {
        JsonObject? result = null;
        apply(() =>
        {
            CheckCurrent();
            long before = EditHistory.Position;
            try { result = edit(); }
            catch
            {
                // A tool can throw after committing a change. Retrying it against the old snapshot
                // could repeat the edit, so check the document and undo cursor before unwinding.
                uncertainWrite = document.Revision != revision || EditHistory.Position != before;
                throw;
            }
            if (document.Revision != revision)
            {
                if (name != "undo")
                {
                    if (EditHistory.Position == before + 1) undoable.Push(EditHistory.Position);
                    else undoable.Clear();
                }
                previous = Snapshot();
                revision = document.Revision;
                Applied++;
                Edited?.Invoke(name);
            }
        });
        return result ?? throw new InvalidOperationException("Edit not executed");
    }

    // Validate the wire representation before looking up native objects. In
    // particular, optional fields sent with an explicit null are not defaults.
    /// <summary>Validate arguments before invoking the registered operation.</summary>
    private static void Validate(JsonObject schema, JsonObject args)
    {
        // Use a consistent invalid-argument failure across tool handlers.
        static JsonException Invalid() => new("Invalid tool arguments");
        if (schema["required"] is JsonArray required && required.Any(k => !args.ContainsKey(k!.GetValue<string>())))
            throw Invalid();
        foreach (var (key, value) in args)
        {
            if (schema["properties"]?[key] is not JsonObject spec || value == null) throw Invalid();
            if (spec["enum"] is JsonArray choices && !choices.Any(c => JsonNode.DeepEquals(c, value))) throw Invalid();
            switch (spec["type"]?.GetValue<string>())
            {
                case "string":
                    var text = value.GetValue<string>();
                    if (text.Contains('\0') || text.Length > (spec["maxLength"]?.GetValue<int>() ?? 4096) ||
                        text.Length < (spec["minLength"]?.GetValue<int>() ?? 0)) throw Invalid();
                    break;
                case "boolean": _ = value.GetValue<bool>(); break;
                case "number":
                case "integer":
                    double n = Number(value);
                    if (n < spec["minimum"]?.GetValue<double>() || n > spec["maximum"]?.GetValue<double>() ||
                        spec["type"]!.GetValue<string>() == "integer" && n != Math.Truncate(n)) throw Invalid();
                    break;
                case "array":
                    if (value is not JsonArray list || list.Count is 0 or > 64 ||
                        list.Any(id => id?.GetValueKind() != JsonValueKind.String)) throw Invalid();
                    break;
                default: throw Invalid();
            }
        }
    }

    /// <summary>Read a numeric tool argument under its field constraints.</summary>
    private static double Number(JsonNode value) => value.GetValueKind() == JsonValueKind.Number &&
        double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
        double.IsFinite(n) ? n : throw new JsonException("Invalid number");

    /// <summary>Resolve a project identifier without rounding it through a floating-point value.</summary>
    private static ulong Id(JsonObject args, string key) =>
        ulong.Parse(args[key]!.GetValue<string>(), NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>Convert tool time in seconds to a frame on the bound sequence.</summary>
    private long Frame(JsonObject args, string key)
    {
        var seconds = Number(args[key]!);
        if (seconds < 0 || seconds > 86400 * 7) throw new JsonException("Invalid time");
        return checked((long)Math.Round(seconds * sequence.FrameRate.Numerator /
            sequence.FrameRate.Denominator, MidpointRounding.AwayFromZero));
    }

    /// <summary>Resolve the preview target against the media or sequence requested by the model.</summary>
    internal AssistantPreview ResolvePreview(JsonObject args)
    {
        CheckCurrent();
        if (args.Any(p => p.Key is not ("frame" or "time" or "footage" or "sequence") || p.Value == null) ||
            args.ContainsKey("frame") == args.ContainsKey("time") ||
            args.ContainsKey("footage") && args.ContainsKey("sequence")) throw new JsonException("Invalid frame request");
        // Resolve against bin membership, never a raw native handle supplied by the provider.
        AssistantPreview target;
        Rational length;
        if (args.ContainsKey("footage"))
        {
            ulong id = Id(args, "footage");
            var source = document.Sources.Single(s => s.Id == id);
            if (source.Width <= 0 || source.Height <= 0) throw new ArgumentException("No picture stream");
            var rate = source.Rate.Numerator > 0 && source.Rate.Denominator > 0 ? source.Rate : sequence.FrameRate;
            target = new(id, 0, rate, source.Width, source.Height);
            length = source.Length;
        }
        else
        {
            var seq = args.ContainsKey("sequence") ? document.Sequences.Single(s => s.Id == Id(args, "sequence")) : sequence;
            target = new(seq.Id, 0, seq.FrameRate, seq.Width, seq.Height);
            length = document.Length(seq.Id);
        }
        long index;
        if (args["frame"] is {} frame)
        {
            if (frame.GetValueKind() != JsonValueKind.Number ||
                !long.TryParse(frame.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out index))
                throw new JsonException("Invalid frame number");
        }
        else
        {
            double seconds = Number(args["time"]!);
            if (seconds < 0) throw new ArgumentOutOfRangeException(nameof(args));
            index = checked((long)Math.Floor(seconds * target.Rate.Numerator / target.Rate.Denominator + 1e-9));
        }
        if (index >= FrameTime.Count(length, target.Rate)) throw new ArgumentOutOfRangeException(nameof(args));
        return target with { Index = index };
    }

    /// <summary>Register operations that inspect or change the live timeline.</summary>
    private void RegisterTimeline()
    {
        Register("undo", "Undo only the last edit made by this prompt. Never undoes previous user work.",
            """{"type":"object","properties":{},"additionalProperties":false}""", true, _ =>
        {
            if (!undoable.TryPeek(out long expected) || EditHistory.Position != expected || !EditHistory.CanUndo)
                throw new InvalidOperationException("Nothing to undo");
            document.Undo();
            undoable.Pop();
            return new JsonObject { ["ok"] = true };
        });
        var queries = document.CreateExampleMcpTools();
        foreach (var item in queries.OpenAITools())
        {
            var function = item!["function"]!;
            string name = function["name"]!.GetValue<string>();
            if (name == ExampleMcpTools.MediaList)
            {
                Register(name, "All imported footage, including unused items and nested bins. Pass next_offset as offset for more. " +
                    "For a still image (still: true) duration is only the default display length, not a limit: place one clip over any legal range with clip_place and use clip_trim to lengthen or shorten it; never place the same still repeatedly to build duration.",
                    """{"type":"object","properties":{"offset":{"type":"integer","minimum":0,"maximum":2147483647},"limit":{"type":"integer","minimum":1,"maximum":100}},"additionalProperties":false}""",
                    false, args => document.ExampleMedia(media, args["offset"] is {} start ? (int)Number(start) : 0,
                        args["limit"] is {} limit ? (int)Number(limit) : 50));
                continue;
            }
            if (name == ExampleMcpTools.EffectTypes && !nodes) continue;
            if (name == ExampleMcpTools.EffectTypes)
            {
                Register(name, "List stackable built-in and OpenFX video effects for effect_add. Search installed plugins by query and use the returned exact type_id.",
                    """{"type":"object","properties":{"query":{"type":"string","maxLength":256}},"additionalProperties":false}""", false, args =>
                {
                    var items = new JsonArray();
                    string query = args["query"]?.GetValue<string>().Trim() ?? "";
                    foreach (var fx in EditorSession.VideoEffects())
                    {
                        if (!fx.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                            !fx.Id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                            !fx.OpenFxGroup.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                        items.Add((JsonNode)new JsonObject { ["name"] = fx.Name, ["type_id"] = fx.Id, ["category"] = fx.OpenFx ? "OpenFX" : fx.Category.ToString(),
                            ["openfx"] = fx.OpenFx, ["group"] = fx.OpenFxGroup });
                    }
                    return new JsonObject { ["effects"] = items, ["count"] = items.Count };
                });
                continue;
            }
            if (name == ExampleMcpTools.TimelineGet)
            {
                Register(name, "Current timeline. Read 100 clips per page in track order. Use next_offset for the next page. Times in seconds.",
                    """{"type":"object","properties":{"sequence":{"type":"string"},"offset":{"type":"integer","minimum":0,"maximum":2147483647}},"additionalProperties":false}""",
                    false, args =>
                    {
                        if (args.ContainsKey("sequence") && Id(args, "sequence") != sequence.Id) throw new JsonException();
                        return document.AssistantTimeline(sequence.Id, args["offset"] is {} n ? (int)Number(n) : 0);
                    });
                continue;
            }
            Register(name, function["description"]!.GetValue<string>(), function["parameters"]!.ToJsonString(), false, args =>
                queries.Call(name, args));
        }

        Register("track_add", "Append an unlocked track to the current sequence.",
            """{"type":"object","properties":{"kind":{"type":"string","enum":["video","audio"]}},"required":["kind"],"additionalProperties":false}""", true, a =>
        {
            var kind = a["kind"]!.GetValue<string>() == "audio" ? TrackMedia.Audio : TrackMedia.Video;
            document.AddTrack(sequence.Id, kind);
            var added = document.Tracks(sequence.Id).Where(t => t.Media == kind).MaxBy(t => t.Index)!;
            return new JsonObject { ["track"] = added.Id.ToString(CultureInfo.InvariantCulture) };
        });
        Register("track_set", "Mute or unmute an unlocked track.",
            """{"type":"object","properties":{"track":{"type":"string"},"muted":{"type":"boolean"}},"required":["track","muted"],"additionalProperties":false}""", true, a =>
        {
            var track = document.Tracks(sequence.Id).Single(t => t.Id == Id(a, "track") && !t.Locked);
            document.SetTrack(track.Id, TrackSwitch.Muted, a["muted"]!.GetValue<bool>());
            return new JsonObject { ["ok"] = true };
        });
        Register("marker_add", "Add a named sequence marker at time in seconds.",
            """{"type":"object","properties":{"time":{"type":"number","minimum":0},"name":{"type":"string","maxLength":128}},"required":["time","name"],"additionalProperties":false}""", true, a =>
        {
            var plan = EditProposal.Resolve(sequence, document.Tracks(sequence.Id), EditProposal.Mark,
                new JsonObject { ["time"] = Frame(a,"time"), ["name"] = a["name"]!.GetValue<string>() });
            document.ApplyProposal(plan, revision);
            return new JsonObject { ["frame"] = plan.Frame };
        });
        Register("title_add", "Insert a title between start and end seconds. Omit track for a free video lane. Only use a free range. Optional inputs cover position, size, font, alignment, outline, glow and caption motion.",
            "{\"type\":\"object\",\"properties\":{\"track\":{\"type\":\"string\"},\"start\":{\"type\":\"number\"},\"end\":{\"type\":\"number\"},\"text\":{\"type\":\"string\",\"minLength\":1}" + TitleOptionalSchema + "},\"required\":[\"start\",\"end\",\"text\"],\"additionalProperties\":false}", true, a =>
        {
            ulong? track = a.ContainsKey("track") ? Id(a, "track") : null;
            long start = Frame(a, "start"), end = Frame(a, "end");
            var before = document.Tracks(sequence.Id);
            if (end <= start) throw new JsonException();
            if (track != null)
            {
                var lane = before.Single(t => t.Id == track && t.Media == TrackMedia.Video && !t.Locked);
                if (lane.Blocks.Any(b => b.IsClip && FrameTime.Count(b.Start, sequence.FrameRate) < end &&
                    FrameTime.Count(b.End, sequence.FrameRate) > start)) throw new JsonException();
            }
            ulong added = document.PlaceTitle(sequence.Id, track, start, end,
                a["text"]!.GetValue<string>(), TitleCreationParameters(a));
            return new JsonObject { ["clip"] = added.ToString(CultureInfo.InvariantCulture) };
        });
    }
}
