using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    /// <summary>Register effect discovery and graph mutation tools.</summary>
    private void RegisterEffects()
    {
        if (!nodes) return;

        // A graph snapshot is valid only for one edit. Resolve both IDs again
        // against the active sequence and its current stack on every call.
        // Bind a clip-scoped effect operation to its input contract.
        void ToolForClip(string name, string description, string fields, string required, bool writes,
            Func<EffectGraph, JsonObject, JsonObject> run)
        {
            string schema = "{\"type\":\"object\",\"properties\":{\"clip\":{\"type\":\"string\"}" + fields +
                "},\"required\":[\"clip\"" + required + "],\"additionalProperties\":false}";
            Register(name, description, schema, writes, args =>
            {
                ulong clip = Id(args, "clip");
                if (!document.Tracks(sequence.Id).Any(t => t.Media == TrackMedia.Video &&
                    (!writes || !t.Locked) && t.Blocks.Any(b => b.IsClip && b.Id == clip)))
                    throw new ArgumentException("Missing or locked video clip");
                var graph = document.Graph(sequence.Id, clip);
                if (writes && graph.Locked) throw new InvalidOperationException("Locked effect stack");
                return run(graph, args);
            });
        }
        const string effect = ",\"effect\":{\"type\":\"string\"}";
        const string effectKey = ",\"effect\"";
        const string param = effect + ",\"input\":{\"type\":\"string\"},\"value\":{\"type\":\"string\",\"maxLength\":160}";
        const string paramKeys = effectKey + ",\"input\",\"value\"";
        ToolForClip("effect_chain", "List editable built-in and OpenFX video effects in stack order.", "", "", false, (graph, _) =>
        {
            var items = new JsonArray();
            foreach (ulong id in graph.Effects)
            {
                var node = graph.Nodes.Single(n => n.Id == id);
                if (FxAvailable(node.Type))
                    items.Add((JsonNode)new JsonObject { ["effect"] = id.ToString(CultureInfo.InvariantCulture),
                        ["type_id"] = node.Type, ["enabled"] = node.Enabled });
            }
            return new JsonObject { ["effects"] = items };
        });
        ToolForClip("effect_add", "Append a built-in or OpenFX video effect by exact type_id from effect_types.",
            ",\"type_id\":{\"type\":\"string\"}", ",\"type_id\"", true, (graph, args) =>
        {
            string type = args["type_id"]!.GetValue<string>();
            if (!FxAvailable(type)) throw new ArgumentException("Effect unavailable. Use effect_types to find a stackable effect");
            document.InsertEffect(graph, type);
            var updated = document.Graph(sequence.Id, graph.Clip);
            ulong added = updated.Effects.Except(graph.Effects).Single();
            return FxResult(added);
        });
        ToolForClip("effect_remove", "Remove one built-in or OpenFX effect from this clip.", effect, effectKey, true, (graph, args) =>
        {
            var node = FxNode(graph, args);
            document.ChangeEffect(graph, node.Id, EditOperation.EffectRemove);
            return FxResult(node.Id);
        });
        ToolForClip("effect_enable", "Enable or bypass a built-in or OpenFX effect.",
            effect + ",\"enabled\":{\"type\":\"boolean\"}", effectKey + ",\"enabled\"", true, (graph, args) =>
        {
            var node = FxNode(graph, args);
            bool enabled = args["enabled"]!.GetValue<bool>();
            if (node.Enabled != enabled) document.ChangeEffect(graph, node.Id, EditOperation.EffectSetEnabled, enabled: enabled);
            return FxResult(node.Id);
        });
        ToolForClip("effect_params", "Read editable numeric parameters of built-in and OpenFX effects, bounds, zero-based choices, base values and key counts.",
            effect, effectKey, false, (graph, args) =>
        {
            var node = FxNode(graph, args);
            var items = new JsonArray();
            foreach (var p in FxFields(graph, node))
            {
                var field = new JsonObject { ["input"] = p.Id, ["label"] = p.Label, ["kind"] = p.Kind.ToString(),
                    ["value"] = p.Value, ["animatable"] = p.Animatable, ["key_count"] = p.Keys.Count };
                if (p.Options.Count > 0) field["options"] = new JsonArray(p.Options.Select(o => (JsonNode?)o).ToArray());
                if (p.Minimum is { } min && min.All(double.IsFinite)) field["min"] = new JsonArray(min.Select(n => (JsonNode?)n).ToArray());
                if (p.Maximum is { } max && max.All(double.IsFinite)) field["max"] = new JsonArray(max.Select(n => (JsonNode?)n).ToArray());
                items.Add((JsonNode)field);
            }
            return new JsonObject { ["params"] = items };
        });
        ToolForClip("effect_set_param", "Set an unanimated numeric input. Use strings, e.g. '0.5', '0'/'1', '20 30' for vectors.",
            param, paramKeys, true, FxSet);
        ToolForClip("effect_keyframe", "Insert or update a linear key at absolute timeline time in seconds. Use numeric strings as in effect_params.",
            param + ",\"time\":{\"type\":\"number\",\"minimum\":0}", paramKeys + ",\"time\"", true, FxSet);
    }

    /// <summary>Enumerate effect choices available to the current editing session.</summary>
    private static bool FxAvailable(string type) => EditorSession.VideoEffects().Any(t => t.Id == type);

    /// <summary>Resolve a specific node inside the requested clip graph.</summary>
    private static GraphNode FxNode(EffectGraph graph, JsonObject args)
    {
        ulong id = Id(args, "effect");
        if (!graph.Effects.Contains(id)) throw new ArgumentException("Not in this clip's stack");
        var node = graph.Nodes.Single(n => n.Id == id);
        if (!FxAvailable(node.Type)) throw new ArgumentException("Effect unavailable in this session");
        return node;
    }

    // Never expose path/text fields or silently replace an upstream connection.
    /// <summary>Expose editable inputs for the chosen effect instance.</summary>
    private IEnumerable<EffectParameter> FxFields(EffectGraph graph, GraphNode node) =>
        document.Parameters(graph, node.Id).Where(p => p.Element == -1 &&
            p.Kind is not (ParameterKind.None or ParameterKind.Text) &&
            !node.Inputs.Any(i => i.Id == p.Id && i.Connected));

    /// <summary>Apply an effect input change through document parameter editing.</summary>
    private JsonObject FxSet(EffectGraph graph, JsonObject args)
    {
        var node = FxNode(graph, args);
        var field = FxFields(graph, node).Single(p => p.Id == args["input"]!.GetValue<string>());
        Rational? time = null;
        if (args.ContainsKey("time"))
        {
            if (!field.Animatable) throw new ArgumentException("Not animatable");
            var rate = sequence.FrameRate;
            var point = new Rational(checked(Frame(args, "time") * rate.Denominator), rate.Numerator);
            time = document.KeyframeTime(sequence.Id, graph.Clip, point, true);
        }
        else if (field.Keys.Count != 0) throw new ArgumentException("Use effect_keyframe for animated inputs");
        // The SDK parser rejects non-finite components, wrong arity and out-of-range values.
        document.SetParameter(graph, node.Id, field, args["value"]!.GetValue<string>(), time);
        return FxResult(node.Id);
    }

    /// <summary>Report the resulting graph state for the next model decision.</summary>
    private static JsonObject FxResult(ulong id) =>
        new() { ["ok"] = true, ["effect"] = id.ToString(CultureInfo.InvariantCulture) };
}
