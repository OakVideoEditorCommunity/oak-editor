using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

/// <summary>OpenAI-compatible access to the read-only example MCP tools.</summary>
public sealed class ExampleMcpTools
{
    public const string ProjectInfo = "project_info";
    public const string TimelineGet = "timeline_get";
    public const string MediaList = "media_list";
    public const string MarkersList = "markers_list";
    public const string EffectTypes = "effect_types";
    public const string History = "history";
    public const string TrackAdd = "track_add";
    public const string ClipSplit = "clip_split";
    public const string MarkerAdd = "marker_add";

    private static readonly string[] readNames =
        [ProjectInfo, TimelineGet, MediaList, MarkersList, EffectTypes, History];
    private readonly Func<string, JsonObject, JsonObject> read;
    private readonly Action<string, JsonObject>? propose;

    public ExampleMcpTools(Func<string, JsonObject, JsonObject> read, Action<string, JsonObject>? propose = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        this.read = read;
        this.propose = propose;
    }

    public JsonArray OpenAITools()
    {
        var tools = new JsonArray();
        foreach (string name in readNames)
        {
            string description = name switch
            {
                ProjectInfo => "Summarize the current project, its sequences and current-sequence marker count.",
                TimelineGet => "Read sequences, tracks, and clips in the current project. Times include exact rationals and seconds.",
                MediaList => "List footage in the current project bin. Private source paths are omitted unless the host explicitly shared them.",
                MarkersList => "List markers on the current sequence.",
                EffectTypes => "List registered built-in and dynamic effect type ids, names, and categories.",
                History => "Report whether undo and redo are available and the current history position.",
                _ => throw new InvalidOperationException()
            };
            JsonObject schema = name == TimelineGet
                ? Schema(new JsonObject
                {
                    ["sequence"] = new JsonObject
                    {
                        ["type"] = "string", ["description"] = "Only return this sequence id (defaults to all sequences)"
                    }
                })
                : Schema(new JsonObject());
            tools.Add((JsonNode)Function(name, description, schema));
        }
        if (propose != null)
        {
            tools.Add((JsonNode)Function(TrackAdd,
                "Propose appending an audio or video track to the current sequence. The user must confirm the proposal.",
                Schema(new JsonObject
                {
                    ["kind"] = new JsonObject
                    {
                        ["type"] = "string", ["enum"] = new JsonArray("video", "audio"),
                        ["description"] = "Track kind"
                    }
                }, "kind")));
            tools.Add((JsonNode)Function(ClipSplit,
                "Propose splitting one unlocked audio or video clip at an interior time in seconds. The user must confirm the proposal.",
                Schema(new JsonObject
                {
                    ["clip"] = new JsonObject { ["type"] = "string", ["description"] = "Clip id from timeline_get" },
                    ["time"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["description"] = "Split time in seconds" }
                }, "clip", "time")));
            tools.Add((JsonNode)Function(MarkerAdd,
                "Propose a marker on the current sequence at a time in seconds. The user must confirm the proposal.",
                Schema(new JsonObject
                {
                    ["time"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["description"] = "Marker time in seconds" },
                    ["name"] = new JsonObject { ["type"] = "string", ["maxLength"] = 128, ["description"] = "Marker label" }
                }, "time")));
        }
        return tools;
    }

    public JsonObject Call(string name, JsonObject? arguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var args = arguments ?? new JsonObject();
        if (Array.IndexOf(readNames, name) >= 0)
        {
            if (name == TimelineGet)
            {
                Only(args, "sequence");
                if (args.ContainsKey("sequence")) String(args, "sequence");
            }
            else Only(args);
            return read(name, args);
        }
        if (propose == null || name is not (TrackAdd or ClipSplit or MarkerAdd))
            throw new InvalidDataException("Tool unavailable");
        string legacy;
        JsonObject translated;
        switch (name)
        {
            case TrackAdd:
                Only(args, "kind");
                string kind = String(args, "kind");
                if (kind is not ("video" or "audio")) throw InvalidArguments();
                legacy = EditProposal.Add;
                translated = new JsonObject { ["type"] = kind };
                break;
            case ClipSplit:
                Only(args, "clip", "time");
                legacy = EditProposal.Split;
                translated = new JsonObject { ["clip"] = String(args, "clip"), ["time"] = Seconds(args) };
                break;
            case MarkerAdd:
                Only(args, "time", "name");
                legacy = EditProposal.Mark;
                translated = new JsonObject { ["time"] = Seconds(args) };
                if (args.ContainsKey("name"))
                {
                    string label = String(args, "name");
                    if (label.Length > 128) throw InvalidArguments();
                    translated["name"] = label;
                }
                break;
            default:
                throw new InvalidOperationException();
        }
        propose(legacy, translated);
        return new JsonObject
        {
            ["ok"] = true, ["proposed"] = true, ["tool"] = name,
            ["note"] = "not applied; awaiting confirmation"
        };
    }

    private static JsonObject Function(string name, string description, JsonObject parameters) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name, ["description"] = description, ["parameters"] = parameters
        }
    };

    private static JsonObject Schema(JsonObject properties, params string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false
        };
        if (required.Length > 0)
        {
            var names = new JsonArray();
            foreach (string name in required) names.Add((JsonNode)JsonValue.Create(name)!);
            schema["required"] = names;
        }
        return schema;
    }

    private static void Only(JsonObject args, params string[] allowed)
    {
        if (args.Any(pair => Array.IndexOf(allowed, pair.Key) < 0)) throw InvalidArguments();
    }

    private static string String(JsonObject args, string key)
    {
        if (args[key] is not JsonValue value || !value.TryGetValue<string>(out string? text) ||
            string.IsNullOrWhiteSpace(text)) throw InvalidArguments();
        return text;
    }

    private static JsonObject Seconds(JsonObject args)
    {
        if (args["time"] is not JsonValue value || !value.TryGetValue<decimal>(out decimal seconds) || seconds < 0)
            throw InvalidArguments();
        string text = seconds.ToString("0.############################", CultureInfo.InvariantCulture);
        int point = text.IndexOf('.');
        string whole = point < 0 ? text : text[..point];
        string fraction = point < 0 ? "" : text[(point + 1)..].TrimEnd('0');
        string digits = (whole + fraction).TrimStart('0');
        if (digits.Length == 0) digits = "0";
        long denominator = 1;
        try
        {
            for (int i = 0; i < fraction.Length; i++) denominator = checked(denominator * 10);
        }
        catch (OverflowException) { throw InvalidArguments(); }
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long numerator))
            throw InvalidArguments();
        long a = numerator, b = denominator;
        while (b != 0) (a, b) = (b, a % b);
        return new JsonObject { ["num"] = numerator / a, ["den"] = denominator / a };
    }

    private static JsonException InvalidArguments() => new("Invalid tool arguments");
}
