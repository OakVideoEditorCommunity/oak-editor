using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    private static readonly string[] PublicTitleInputs =
    [
        "plain_text_in", "pos_in", "size_in", "font_family_in", "font_size_in",
        "outline_enabled_in", "outline_color_in", "outline_width_in",
        "glow_enabled_in", "glow_color_in", "glow_radius_in", "color_in",
        "auto_size_in", "halign_in", "valign_in", "args_in",
        "caption_motion_in", "caption_duration_in"
    ];

    private const string TitleOptionalSchema =
        """
        ,"pos_in":{"type":"string","maxLength":160},"size_in":{"type":"string","maxLength":160}
        ,"font_family_in":{"type":"string","maxLength":256},"font_size_in":{"type":"string","maxLength":160}
        ,"outline_enabled_in":{"type":"string","maxLength":160},"outline_color_in":{"type":"string","maxLength":160}
        ,"outline_width_in":{"type":"string","maxLength":160},"glow_enabled_in":{"type":"string","maxLength":160}
        ,"glow_color_in":{"type":"string","maxLength":160},"glow_radius_in":{"type":"string","maxLength":160}
        ,"color_in":{"type":"string","maxLength":160},"auto_size_in":{"type":"string","maxLength":160}
        ,"halign_in":{"type":"string","maxLength":160},"valign_in":{"type":"string","maxLength":160}
        ,"args_in":{"type":"string","maxLength":4096},"caption_motion_in":{"type":"string","maxLength":160}
        ,"caption_duration_in":{"type":"string","maxLength":160}
        """;

    /// <summary>Register title creation and editing operations for the active timeline.</summary>
    private void RegisterTitles()
    {
        // Describe the input contract of a title tool.
        void ToolForTitle(string name, string description, string fields, string required, bool writes,
            Func<EffectGraph, ulong, JsonObject, JsonObject> run)
        {
            string schema = "{\"type\":\"object\",\"properties\":{\"clip\":{\"type\":\"string\"}" + fields +
                "},\"required\":[\"clip\"" + required + "],\"additionalProperties\":false}";
            Register(name, description, schema, writes, args =>
            {
                ulong clip = Id(args, "clip");
                if (!document.Tracks(sequence.Id).Any(t => t.Media == TrackMedia.Video &&
                    (!writes || !t.Locked) && t.Blocks.Any(b => b.IsClip && b.Id == clip)))
                    throw new ArgumentException("Missing or locked text clip");
                var graph = document.Graph(sequence.Id, clip);
                if (writes && graph.Locked) throw new InvalidOperationException("Locked effect stack");
                if (document.Title(graph) is not { } title) throw new ArgumentException("Not a plain text clip");
                return run(graph, title.Node, args);
            });
        }

        ToolForTitle("title_params", "Read all public plain-text generator inputs, including position, size, font, alignment, outline, glow and caption motion.",
            "", "", false, (graph, node, _) =>
        {
            var items = new JsonArray();
            foreach (var p in TitleFields(graph, node))
            {
                var field = new JsonObject { ["input"] = p.Id, ["element"] = p.Element, ["label"] = p.Label,
                    ["kind"] = p.Kind.ToString(), ["value"] = p.Value, ["animatable"] = p.Animatable,
                    ["key_count"] = p.Keys.Count };
                if (p.Options.Count > 0) field["options"] = new JsonArray(p.Options.Select(o => (JsonNode?)o).ToArray());
                if (p.Minimum is { } min && min.All(double.IsFinite)) field["min"] = new JsonArray(min.Select(n => (JsonNode?)n).ToArray());
                if (p.Maximum is { } max && max.All(double.IsFinite)) field["max"] = new JsonArray(max.Select(n => (JsonNode?)n).ToArray());
                items.Add((JsonNode)field);
            }
            return new JsonObject { ["params"] = items };
        });
        ToolForTitle("title_set_param", "Set any public plain-text generator input. Use numeric strings, vectors such as '20 30', or text. args_in uses element 1.",
            ",\"input\":{\"type\":\"string\"},\"value\":{\"type\":\"string\",\"maxLength\":4096},\"element\":{\"type\":\"integer\",\"minimum\":-1,\"maximum\":64}",
            ",\"input\",\"value\"", true, (graph, node, args) =>
        {
            string id = args["input"]!.GetValue<string>();
            int element = args["element"] is { } value ? (int)Number(value) : id == "args_in" ? 1 : -1;
            var field = TitleFields(graph, node).SingleOrDefault(p => p.Id == id && p.Element == element);
            if (field == null && id == "args_in" && element >= 1)
                field = new(id, "Arguments", element, ParameterKind.Text, "", false, [], []);
            if (field == null) throw new ArgumentException("Missing public title input");
            if (field.Keys.Count != 0) throw new ArgumentException("Animated title inputs are not editable by this tool");
            document.SetParameter(graph, node, field, args["value"]!.GetValue<string>());
            return new JsonObject { ["ok"] = true, ["clip"] = graph.Clip.ToString(CultureInfo.InvariantCulture) };
        });
    }

    /// <summary>Expose the title parameters available to the assistant.</summary>
    private IEnumerable<EffectParameter> TitleFields(EffectGraph graph, ulong node) =>
        document.Parameters(graph, node).Where(p => PublicTitleInputs.Contains(p.Id) &&
            p.Kind is not ParameterKind.None);

    /// <summary>Collect the initial field values used when placing a new title.</summary>
    private Dictionary<string, string> TitleCreationParameters(JsonObject args)
    {
        var parameters = new Dictionary<string, string>();
        foreach (string id in PublicTitleInputs)
            if (id != "plain_text_in" && args[id] is { } value)
                parameters.Add(id, value.GetValue<string>());
        return parameters;
    }
}
