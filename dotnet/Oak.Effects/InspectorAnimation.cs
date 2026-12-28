using System.Text.Json.Nodes;
namespace OakEffects;

public sealed partial class InspectorDialog
{
    double Local => vm.Frame / vm.Fps - vm.Rows[vm.Selection].Start;
    JsonObject NewKey(double value)
    {
        var (n, d) = Editor.Time(Local);
        return LayerFactory.Object(LayerFactory.Fields(("time", new[] { n, d }), ("value", value), ("mode", "linear")));
    }
    void Animation(JsonObject o)
    {
        Hint.Text = L.T("Layer-local seconds. Scale and opacity are ratios. Source time overrides the source in point.");
        var curves = o["curves"] ??= new JsonObject();
        foreach (string prop in o["type_id"] == null ? Properties : o["params"]!.AsObject().Select(p => p.Key).ToArray())
        {
            var row = ButtonRow(prop, $"{curves[prop]?.AsArray().Count ?? 0} keys  ›", () =>
            {
                var keys = (curves[prop] ??= new JsonArray()).AsArray();
                Push(prop, () =>
                {
                    Hint.Text = L.T("Add at the playhead. Edit the time to move a key. Bézier handles are relative time and value offsets.");
                    List(keys, "Key", () => NewKey(o["type_id"] != null ? Parse(o["params"]![prop]!.ToString()) : prop is "scale_x" or "scale_y" or "opacity" or "saturation" ? 1 : 0), n =>
                    {
                        var key = n.AsObject();
                        Time(key, "time", "Time · seconds");
                        Number(key, "value", "Value");
                        Text(key, "mode", "Interpolation", "linear", "linear", "hold", "bezier");
                        Tuple(key, "incoming", "In · Δt, Δvalue", "0, 0");
                        Tuple(key, "outgoing", "Out · Δt, Δvalue", "0, 0");
                    }, false);
                });
            });
            if (curves[prop] != null)
                row.Remove = () => curves.AsObject().Remove(prop);
        }
    }
    void Expressions(JsonObject o)
    {
        Hint.Text = L.T("Expressions override scalar curves. Property references read raw curves without recursion.");
        var expressions = (o["expressions"] ??= new JsonObject()).AsObject();
        foreach (var name in Properties)
            Section(expressions, name, name, () => JsonValue.Create("value")!, _ => Expression(expressions, name));
    }
    void Expression(JsonNode parent, string key)
    {
        JsonNode Read() => parent is JsonArray ? parent[int.Parse(key)]! : parent[key]!;
        void Set(JsonNode v)
        {
            if (parent is JsonArray)
                parent[int.Parse(key)] = v;
            else
                parent[key] = v;
        }
        var node = Read();
        var kind = node is JsonObject obj ? obj.First().Key : node.ToString();
        var op = Add(new("Operation")
        {
            Choices = ["time", "value", "constant", "property", "loop", "sin", "cos", "add", "mul"],
            Choice = kind
        });
        ButtonRow("Change operation", "Replace", () =>
        {
            JsonNode next = op.Choice switch
            {
                "time" or "value" => JsonValue.Create(op.Choice)!,
                "property" => LayerFactory.Object(LayerFactory.Fields(("property", new object[] { layer["id"]!.GetValue<ulong>(), "x" }))),
                "constant" or "loop" => new JsonObject { [op.Choice] = 1 },
                "sin" or "cos" => new JsonObject { [op.Choice] = "time" },
                _ => new JsonObject { [op.Choice!] = new JsonArray("time", "value") }
            };
            Set(next);
            Refresh();
        });
        if (kind is "constant" or "loop")
            Number(node.AsObject(), kind, kind);
        if (kind == "property")
        {
            var pair = node[kind]!;
            Field("Layer ID", pair[0]!.ToString(), v => pair[0] = ulong.Parse(v));
            Field("Property", pair[1]!.ToString(), v => pair[1] = v, Properties.Where(p => p != "source_time").ToArray());
        }
        if (kind is "sin" or "cos")
            Page("Argument", () => Expression(node, kind));
        if (kind is "add" or "mul")
        {
            Page("Left", () => Expression(node[kind]!, "0"));
            Page("Right", () => Expression(node[kind]!, "1"));
        }
    }
    void EffectFields(JsonObject o)
    {
        Hint.Text = L.T("Use native input IDs. Vectors contain comma-separated components. Only use trusted, installed OpenFX IDs.");
        Text(o, "type_id", "Effect ID");
        Text(o, "input", "Input name", "Source");
        Flag(o, "enabled", "Enabled", true);
        if (o["params"] is JsonObject { Count: > 0 })
            Page("Animation", () => Animation(o));
        var effect = o["type_id"]!.ToString().Split('.').Last();
        if (effect == "colormatrix")
        {
            foreach (string preset in new[] { "Identity matrix", "Swap red and blue", "Show alpha", "Grayscale" })
            {
                ButtonRow("Source channels", preset, () =>
                {
                    var matrix = new JsonObject();
                    for (int i = 0; i < 16; i++)
                    {
                        int row = i / 4, col = i % 4;
                        double value = preset switch
                        {
                            "Swap red and blue" => col == (row == 0 ? 2 : row == 2 ? 0 : row) ? 1 : 0,
                            "Show alpha" => col == 3 ? 1 : 0,
                            "Grayscale" when row < 3 => new[] { 0.27222872, 0.67408177, 0.05368952, 0 }[col],
                            _ => row == col ? 1 : 0
                        };
                        matrix["m" + i] = value;
                    }
                    o["params"] = matrix;
                    Refresh();
                });
            }
        }
        if (effect is "chromakey" or "colordifferencekey")
        {
            var p = (o["params"] ??= new JsonObject()).AsObject();
            Field("Key output", Parse(p["mask_only_in"]?.ToString() ?? "0") != 0 ? "Matte only" : "Color output", v => p["mask_only_in"] = v == "Matte only" ? 1 : 0, "Color output", "Matte only");
        }
        if (effect is "merge" or "keymix" or "chromakey" or "colordifferencekey")
        {
            var choices = vm.Layers.Take(vm.Index).SelectMany(l =>
            {
                var label = $"{l!["id"]} · {l["name"]}";
                return Editor.PortId(l) == 0 ? new[] { label } :
                    new[] { label, $"{Editor.PortId(l)} · {L.T("Node graph")} · {l["name"]}" };
            }).ToArray();
            string[] slots = effect switch
            {
                "merge" => ["blend_in"],
                "keymix" => ["blend_in", "mask_in"],
                _ => ["core_in", "garbage_in"]
            };
            foreach (var slot in slots)
            {
                var id = o["sources"]?[slot]?.ToString();
                Field(slot, choices.FirstOrDefault(x => x.Split(' ')[0] == id) ?? "None", v =>
                {
                    var sources = (o["sources"] ??= new JsonObject()).AsObject();
                    if (v == "None")
                        sources.Remove(slot);
                    else
                        sources[slot] = ulong.Parse(v.Split(' ')[0]);
                }, ["None", .. choices]);
            }
        }
        foreach (var kind in new[] { "params", "vectors" })
        {
            Section(o, kind, kind == "params" ? "Numeric inputs" : "Vector inputs", () => new JsonObject(), p =>
            {
                var map = p.AsObject();
                foreach (var name in map.Select(k => k.Key).ToArray())
                {
                    if (kind == "params")
                        Number(map, name, name);
                    else
                        Tuple(map, name, name);
                    rows[^1].Remove = () => { map.Remove(name); if (kind == "params") o["curves"]?.AsObject().Remove(name); };
                }
                var key = Add(new("Input ID"));
                ButtonRow("New input", "+ Add", () =>
                {
                    var id = key.Value.Trim();
                    if (id.Length == 0 || map.ContainsKey(id))
                        throw new ArgumentException("Enter a unique input ID");
                    map[id] = kind == "params" ? JsonValue.Create(0) : new JsonArray(1, 1, 1, 1);
                    Refresh();
                });
            });
        }
    }
}
