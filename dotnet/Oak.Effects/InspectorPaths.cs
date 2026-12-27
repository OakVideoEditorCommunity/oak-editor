using System.Text.Json.Nodes;
namespace OakEffects;

public sealed partial class InspectorDialog
{
    JsonNode NewContour()
    {
        double w = vm.Width / 4d, h = vm.Height / 4d;
        double[] V(double x, double y) => [x, y, 0, 0, 0, 0];
        return LayerFactory.Object(LayerFactory.Fields(("keys", new[] { LayerFactory.Fields(("time", new[] { 0, 1 }), ("vertices", new[] { V(w, h), V(3 * w, h), V(3 * w, 3 * h), V(w, 3 * h) })) })));
    }
    void Shape(JsonObject o)
    {
        Section(o, "operators", "Shape operators", () => new JsonArray(), list => List(list.AsArray(), "Operator", () => LayerFactory.Object(LayerFactory.Fields(("kind", "trim"), ("amount", 100))), node =>
        {
            var op = node.AsObject();
            Text(op, "kind", "Operation", "trim", "trim", "repeat", "union", "subtract", "intersect", "xor", "offset", "round", "wiggle", "pucker", "twist", "zig_zag");
            Number(op, "amount", "Amount · end % / px / degrees");
            Section(op, "keys", "Animation", () => new JsonArray(), keys => List(keys.AsArray(), "Key", () => NewKey(Parse(op["amount"]!.ToString())), n =>
            {
                var k = n.AsObject();
                Time(k, "time", "Time · seconds");
                Number(k, "value", "Value");
                Text(k, "mode", "Interpolation", "linear", "linear", "hold", "bezier");
                Tuple(k, "incoming", "In · Δt, Δvalue", "0, 0");
                Tuple(k, "outgoing", "Out · Δt, Δvalue", "0, 0");
            }, false));
            Number(op, "speed", "Change per second");
            Number(op, "count", "Copies or ridges", 1);
            Number(op, "x", "X · center / step / trim start %");
            Number(op, "y", "Y · center / step");
        }));
        Flag(o, "even_odd", "Even–odd fill");
        Tuple(o, "transform", "a, b, c, d, tx, ty", "1, 0, 0, 1, 0, 0");
        Section(o, "fill", "Fill", Solid, b => Brush(b.AsObject()));
        Section(o, "stroke", "Stroke", () => LayerFactory.Object(LayerFactory.Fields(("brush", Solid()), ("width", 3))), s =>
        {
            var stroke = s.AsObject();
            Page("Paint", () => Brush(stroke["brush"]!.AsObject()));
            Number(stroke, "width", "Width · px");
            Number(stroke, "offset", "Dash offset");
            Tuple(stroke, "dash", "Dash lengths");
            Number(stroke, "miter_limit", "Miter limit", 4);
            Text(stroke, "cap", "Cap", "butt", "butt", "round", "square");
            Text(stroke, "join", "Join", "miter", "miter", "round", "bevel");
        });
        List(o["contours"]!.AsArray(), "Contour", NewContour, n => Contour(n.AsObject(), false));
    }
    static JsonObject Solid() => LayerFactory.Object(LayerFactory.Fields(("solid", new[] { 255, 255, 255, 255 })));
    void Brush(JsonObject o)
    {
        var kind = o.First().Key;
        var mode = Add(new("Paint type")
        {
            Choices = ["solid", "linear", "radial"],
            Choice = kind
        });
        ButtonRow("Change paint", "Replace", () =>
        {
            var stops = new object[] { new object[] { 0, new[] { 255, 255, 255, 255 } }, new object[] { 1, new[] { 70, 50, 150, 255 } } };
            int x = vm.Width / 2, y = vm.Height / 2;
            var brush = mode.Choice switch
            {
                "linear" => LayerFactory.Object(LayerFactory.Fields(("linear", LayerFactory.Fields(("from", new[] { 0, 0 }), ("to", new[] { x, y }), ("stops", stops))))),
                "radial" => LayerFactory.Object(LayerFactory.Fields(("radial", LayerFactory.Fields(("center", new[] { x, y }), ("radius", Math.Max(y, 1)), ("stops", stops))))),
                _ => Solid()
            };
            o.Clear();
            o[brush.First().Key] = brush.First().Value!.DeepClone();
            Refresh();
        });
        if (kind == "solid")
        {
            Tuple(o, "solid", "R, G, B, A · 0–255");
            return;
        }
        var gradient = o[kind]!.AsObject();
        if (kind == "linear")
        {
            Tuple(gradient, "from", "Start · x, y");
            Tuple(gradient, "to", "End · x, y");
        }
        else
        {
            Tuple(gradient, "center", "Center · x, y");
            Number(gradient, "radius", "Radius");
        }
        List(gradient["stops"]!.AsArray(), "Stop", () => new JsonArray(0.5, new JsonArray(255, 255, 255, 255)), n =>
        {
            Field("Position · 0–1", n[0]!.ToString(), v => n[0] = Parse(v));
            Field("R, G, B, A", Join(n[1]!.AsArray()), v => n[1] = Numbers(v));
        }, false);
    }
    void Contour(JsonObject o, bool mask)
    {
        Flag(o, "closed", "Closed", true);
        if (mask)
        {
            Number(o, "stroke", "Outline width");
            Number(o, "feather", "Feather · px");
            Flag(o, "invert", "Invert");
        }
        var keys = o["keys"]!.AsArray();
        ButtonRow("Topology", "+ Vertex on every key", () =>
        {
            foreach (var key in keys)
            {
                var points = key!["vertices"]!.AsArray();
                var last = points[^1]!;
                var v = last.DeepClone();
                v[0] = Parse(last[0]!.ToString()) + 20;
                points.Add(v);
            }
            Refresh();
        });
        ButtonRow("Topology", "Remove last vertex", () =>
        {
            foreach (var key in keys)
            {
                var points = key!["vertices"]!.AsArray();
                if (points.Count > 2)
                    points.RemoveAt(points.Count - 1);
            }
            Refresh();
        });
        List(keys, "Path key", () =>
        {
            var key = keys[0]!.DeepClone();
            var (n, d) = Editor.Time(Local);
            key["time"] = new JsonArray(n, d);
            return key;
        }, key =>
        {
            Time(key.AsObject(), "time", "Time · seconds");
            var points = key["vertices"]!.AsArray();
            foreach (var index in Enumerable.Range(0, points.Count))
                Field($"Vertex {index + 1} · x,y,in,out", Join(points[index]!.AsArray()), v => points[index] = Numbers(v));
        }, false);
    }
}
