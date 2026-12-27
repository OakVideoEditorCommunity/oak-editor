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
    private static object Contour(params int[][] vertices) =>
        LayerFactory.Fields(("keys", new[] { LayerFactory.Fields(("time", new[] { 0, 1 }), ("vertices", vertices)) }));
    private static int[] V(int x, int y, int ix = 0, int iy = 0, int ox = 0, int oy = 0) => [x, y, ix, iy, ox, oy];
    public static JsonObject Title(ulong id, int width = 1280, int height = 720) => Object(LayerFactory.Fields(("id", id), ("name", L.T("Title")), ("source", LayerFactory.Fields(("text", LayerFactory.Fields(("size", new[] { Math.Max(1, width * 4 / 5), Math.Max(1, height / 2) }), ("text", L.T("Title")), ("points", Math.Clamp(height / 12, 1, 512)), ("rgba", new[] { 255, 245, 222, 255 }))))), ("curves", LayerFactory.Fields(("x", new[] { Point(0, width / 10) }), ("y", new[] { Point(0, height / 8) })))));
    public static JsonObject Shape(ulong id, int width = 1280, int height = 720)
    {
        int x = width / 2, y = height / 2, r = Math.Max(1, Math.Min(width, height) * 2 / 9);
        var diamond = LayerFactory.Fields(("contours", new[] { Contour(V(x, y - r), V(x + r, y), V(x, y + r), V(x - r, y)) }), ("fill", LayerFactory.Fields(("linear", LayerFactory.Fields(("from", new[] { x, y - r }), ("to", new[] { x, y + r }), ("stops", new object[]{
                new object[]{0,new[]{254,213,157,255}},new object[]{1,new[]{239,92,132,255}}}))))), ("stroke", LayerFactory.Fields(("brush", LayerFactory.Fields(("solid", new[] { 255, 243, 211, 255 }))), ("width", 4), ("join", "round"))));
        return Object(LayerFactory.Fields(("id", id), ("name", "Diamond"), ("source", LayerFactory.Fields(("vector", LayerFactory.Fields(("size", new[] { width, height }), ("shapes", new[] { diamond })))))));
    }

}
