using Avalonia;
using System.Text.Json.Nodes;
using SkiaSharp;

namespace OakEffects;

public sealed partial class PathCanvas
{
    static Matrix ShapeMatrix(JsonNode shape) => shape["transform"] is JsonArray a
        ? new Matrix(Number(a[0]), Number(a[1]), Number(a[2]), Number(a[3]), Number(a[4]), Number(a[5]))
        : Matrix.Identity;

    internal static Rect VectorInk(Editor vm, JsonObject source, Rect canvas)
    {
        Rect? ink = null;
        foreach (var item in source["shapes"]!.AsArray())
        {
            var shape = item!;
            var tr = ShapeMatrix(shape);
            using var path = new SKPath();
            foreach (var contour in shape["contours"]!.AsArray())
            {
                var points = PointsAt(contour!["keys"]!.AsArray(),vm.LocalTime);
                var outline = new Outline(contour.AsObject(),points,tr,contour["closed"]?.GetValue<bool>() ?? true,vm.LocalTime);
                SKPoint P(int i, int offset = 0)
                {
                    var p = Position(new(outline,i,offset));
                    return new((float)p.X,(float)p.Y);
                }
                path.MoveTo(P(0));
                for (int i=1; i<points.Count+(outline.Closed ? 1 : 0); i++)
                {
                    int j = i%points.Count;
                    path.CubicTo(P(i-1,4),P(j,2),P(j));
                }
            }
            var box = path.TightBounds;
            double r = shape["stroke"]?["width"] is {} w ? Number(w)/2 : 0;
            double dx = 1+r*Math.Sqrt(tr.M11*tr.M11+tr.M21*tr.M21);
            double dy = 1+r*Math.Sqrt(tr.M12*tr.M12+tr.M22*tr.M22);
            var rect = new Rect(box.Left-dx,box.Top-dy,box.Width+2*dx,box.Height+2*dy);
            ink = ink?.Union(rect) ?? rect;
        }
        if (ink is not {} bounds) return canvas;
        double radius = vm.FilterRows.Single(c => c.Spec.Id=="blur").Initial;
        if (vm.Selected?["effects"] is JsonArray effects)
            foreach (var effect in effects)
            {
                if (effect!["enabled"]?.GetValue<bool>() == false) continue;
                var key = effect["type_id"]?.ToString() switch
                {
                    "blur" => "radius",
                    "org.olivevideoeditor.Olive.blur" => "radius_in",
                    _ => null
                };
                if (key != null && effect["params"]?[key] is JsonValue v &&
                    double.TryParse(v.ToString(),System.Globalization.CultureInfo.InvariantCulture,out var amount))
                    radius += Math.Max(0,amount) * (key == "radius_in" && (effect["params"]?["method_in"]?.ToString() ?? "1") == "1" ? 3 : 1);
            }
        bounds = bounds.Inflate(Math.Ceiling(radius)).Intersect(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0) return canvas;
        return new Rect(new Point(Math.Floor(bounds.Left),Math.Floor(bounds.Top)),
            new Point(Math.Ceiling(bounds.Right),Math.Ceiling(bounds.Bottom)));
    }
}
