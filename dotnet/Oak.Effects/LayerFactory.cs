using System.Text.Json;
using System.Text.Json.Nodes;

namespace OakEffects;

internal static class LayerFactory
{
    private static JsonNode? Value(object? value) => value switch
    {
        null => null, JsonNode n => n.DeepClone(), string s => s, bool b => b,
        byte b => b, int i => i, uint u => u, long l => l, ulong id => id, float f => f, double d => d,
        System.Collections.IEnumerable a => new JsonArray(a.Cast<object?>().Select(Value).ToArray()),
        _ => throw new InvalidDataException("Unsupported composition value")
    };
    internal static JsonObject Fields(params (string Name,object? Value)[] entries)
    {
        var result = new JsonObject();
        foreach(var pair in entries) result[pair.Name]=Value(pair.Value);
        return result;
    }
    internal static JsonObject Object(JsonObject node)=>node;
    private static object Point(int t, double v) => LayerFactory.Fields(("time", new[] { t, 1 }), ("value", v));
    public static JsonObject Title(ulong id, int width = 1280, int height = 720) => Object(LayerFactory.Fields(("id", id), ("name", L.T("Title")), ("source", LayerFactory.Fields(("text", LayerFactory.Fields(("size", new[] { Math.Max(1, width * 4 / 5), Math.Max(1, height / 2) }), ("text", L.T("Title")), ("points", Math.Clamp(height / 12, 1, 512)), ("rgba", new[] { 255, 245, 222, 255 }))))), ("curves", LayerFactory.Fields(("x", new[] { Point(0, width / 10) }), ("y", new[] { Point(0, height / 8) })))));
    internal static double[][] Polygon(double x, double y, double radius, int sides) =>
        Enumerable.Range(0,sides).Select(i =>
        {
            double a = i * Math.Tau / sides;
            return new double[] { x + radius*Math.Sin(a), y - radius*Math.Cos(a), 0, 0, 0, 0 };
        }).ToArray();

    public static JsonObject Shape(ulong id, int width = 1280, int height = 720,
        string kind = "Diamond", int sides = 5, IReadOnlyList<Avalonia.Point>? drawing = null)
    {
        double x = width / 2d, y = height / 2d, r = Math.Max(1, Math.Min(width, height) * 2d / 9);
        double k = r * 4 * (Math.Sqrt(2) - 1) / 3;
        static double[] V(double x, double y, double ix = 0, double iy = 0, double ox = 0, double oy = 0)
            => [x, y, ix, iy, ox, oy];
        sides = kind == "Diamond" ? 4 : Math.Clamp(sides, 3, 128);
        double[][] vertices = kind switch
        {
            "Rectangle" => [V(x-1.5*r,y-r), V(x+1.5*r,y-r), V(x+1.5*r,y+r), V(x-1.5*r,y+r)],
            "Circle" => [V(x,y-r,-k,0,k,0), V(x+r,y,0,-k,0,k), V(x,y+r,k,0,-k,0), V(x-r,y,0,k,0,-k)],
            "Straight line" => [V(x-1.5*r,y), V(x+1.5*r,y)],
            "Freehand" when drawing is { Count: >= 2 and <= 4096 } => drawing.Select(p => V(p.X,p.Y)).ToArray(),
            "Polygon" or "Diamond" => Polygon(x,y,r,sides),
            _ => throw new ArgumentException(nameof(kind))
        };
        bool closed = kind is not ("Straight line" or "Freehand");
        var key = Fields(("time", new[] { 0, 1 }), ("vertices", vertices));
        var contour = Fields(("closed",closed), ("keys",new[] { key }));
        var stroke = Fields(("brush",Fields(("solid",new[] { 255,243,211,255 }))), ("width",4), ("join","round"));
        var shape = Fields(("contours",new[] { contour }), ("stroke",stroke));
        if (closed)
        {
            var gradient = Fields(("from",new[] { x,y-r }), ("to",new[] { x,y+r }),
                ("stops",new object[] { new object[] { 0,new[] { 254,213,157,255 } },
                                        new object[] { 1,new[] { 239,92,132,255 } } }));
            shape["fill"] = Fields(("linear",gradient));
        }
        var vector = Fields(("size",new[] { width,height }), ("shapes",new[] { shape }));
        return Fields(("id",id), ("name",L.T(kind)), ("source",Fields(("vector",vector))));
    }
}
