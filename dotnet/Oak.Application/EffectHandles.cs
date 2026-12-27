using System.Globalization;

namespace Oak.Application;

/// <summary>Geometry frozen at pointer-down. Deltas are cumulative sequence pixels,
/// independent of viewport zoom, preview resolution and DPI.</summary>
public sealed class EffectHandles
{
    // Clockwise from top left, followed by the transform's move handle.
    private static readonly (int X, int Y)[] Directions =
        [(-1, -1), (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (0, 0)];

    private readonly int width, height;
    private readonly bool crop, uniform, box, checker, mask;
    private readonly (double X, double Y) extent;
    private readonly string[]? pointFields;
    private readonly (int Width, int Height)? source;
    private readonly string kind;
    private readonly double left, top, right, bottom, sin, cos;
    private readonly (double X, double Y) position, scale, anchor;

    public IReadOnlyList<(double X, double Y)> Points { get; }

    /// <summary>True for polygons whose last vertex connects back to the first.</summary>
    public bool Closed { get; }

    /// <summary>Select crop or transform geometry for the legacy two-mode caller.</summary>
    public EffectHandles(bool crop, int width, int height, IReadOnlyDictionary<string, string> values)
        : this(crop ? "crop" : "transform", width, height, values) { }

    /// <summary>Rebuild handle geometry from edited values using the current coordinate system.</summary>
    public EffectHandles Repositioned(IReadOnlyDictionary<string, string> values) =>
        new(kind, width, height, values, source);

    /// <summary>Interpret the node’s fields in sequence space for hit testing and dragging.</summary>
    public EffectHandles(string kind, int width, int height, IReadOnlyDictionary<string, string> values,
        (int Width, int Height)? source = null)
    {
        this.kind = kind;
        this.source = source;
        crop = kind == "crop";
        mask = kind == "mask";
        Closed = mask;
        checker = kind == "checkerboard";
        box = checker || kind is "text3" or "text2" or "shape";
        pointFields = kind switch
        {
            "mask" => MaskFields(values),
            "position" => ["offset_in"],
            "cornerpin" => ["top_left_in", "top_right_in", "bottom_right_in", "bottom_left_in"],
            "blur" => ["radial_center_in"],
            "swirl" => ["pos_in"],
            "tile" or "ripple" => ["position_in"],
            "ramp" => ["point0_in", "point1_in"],
            _ => null
        };
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        extent = (source?.Width ?? width, source?.Height ?? height);
        this.width = width;
        this.height = height;
        // Constrain a crop side to its normalized range.
        double Side(string key) => Math.Clamp(Number(values.GetValueOrDefault(key), 0), 0, 1);
        // Read paired components with a fallback for missing coordinates.
        (double, double) Pair(string key, double fallback)
        {
            var parts = values.GetValueOrDefault(key)?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return parts is [var x, var y] ? (Number(x, fallback), Number(y, fallback)) : (fallback, fallback);
        }

        if (pointFields != null)
        {
            Points = Array.AsReadOnly(pointFields.Select(field =>
            {
                var (x, y) = Pair(field, 0);
                // Mask vertices are sequence pixels about the centre with Y up.
                if (mask) return (width / 2d + x, height / 2d - y);
                var center = CenterOffset(field, width, height);
                return (width / 2d - center.X + x, height / 2d - center.Y + y);
            }).ToArray());
            return;
        }
        if (box)
        {
            // Text and shape extents are full sizes about their centre. A checker
            // cell spans one period on each side of the fixed pattern origin.
            extent = Pair("size_in", 1);
            position = checker ? (0, 0) : Pair("pos_in", 0);
            scale = checker ? (2, 2) : (1, 1);
            cos = 1;
        }
        else if (crop)
        {
            // Even with fill_in, editing happens in pre-fill source coordinates.
            left = Side("left_in");
            top = Side("top_in");
            right = Side("right_in");
            bottom = Side("bottom_in");
        }
        else
        {
            position = Pair("pos_in", 0);
            anchor = Pair("anchor_in", 0);
            scale = Pair("scale_in", 1);
            var flag = values.GetValueOrDefault("uniform_scale_in");
            uniform = bool.TryParse(flag, out bool enabled) ? enabled : Number(flag, 1) != 0;
            (sin, cos) = Math.SinCos(Number(values.GetValueOrDefault("rot_in"), 0) % 360 * Math.PI / 180);
        }
        var points = new (double, double)[crop || checker ? 8 : 9];
        for (int i = 0; i < points.Length; i++)
        {
            var (x, y) = Directions[i];
            if (crop)
            {
                points[i] = (width * (left + (1 - left - right) * (x + 1) / 2),
                    height * (top + (1 - top - bottom) * (y + 1) / 2));
                continue;
            }
            // MatrixGenerator applies T(position) R S T(-anchor) about the frame center.
            double u = (x * extent.X / 2d - anchor.X) * scale.X;
            double v = (y * extent.Y / 2d - anchor.Y) * (uniform ? scale.X : scale.Y);
            points[i] = (width / 2d + position.X + cos * u - sin * v,
                height / 2d + position.Y + sin * u + cos * v);
        }
        Points = Array.AsReadOnly(points);
    }

    // Corner pins store offsets relative to their own corner. All other
    // point controls store offsets from the centre of the sequence.
    /// <summary>Compute the displacement needed to align the selected position field with the canvas
    /// center.</summary>
    public static (double X, double Y) CenterOffset(string field, int width, int height) => field switch
    {
        "top_left_in" => (width / 2d, height / 2d),
        "top_right_in" => (-width / 2d, height / 2d),
        "bottom_right_in" => (-width / 2d, -height / 2d),
        "bottom_left_in" => (width / 2d, -height / 2d),
        _ => (0, 0)
    };

    // Mask stores a contiguous vertex list points_in[0] .. points_in[N-1].
    /// <summary>Identify the available mask coordinates in the parameter set.</summary>
    private static string[] MaskFields(IReadOnlyDictionary<string, string> values)
    {
        int count = 0;
        while (count < 64 && values.ContainsKey($"points_in[{count}]")) count++;
        return count < 3 ? [] : Enumerable.Range(0, count).Select(i => $"points_in[{i}]").ToArray();
    }

    /// <summary>Keep malformed or nonfinite field text out of handle geometry.</summary>
    private static double Number(string? text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n)
            ? n : fallback;

    /// <summary>Calculate a set of parameter replacements from the initial drag position.</summary>
    public IReadOnlyDictionary<string, string> Drag(int index, double dx, double dy)
    {
        if ((uint)index >= Points.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (!double.IsFinite(dx)) throw new ArgumentOutOfRangeException(nameof(dx));
        if (!double.IsFinite(dy)) throw new ArgumentOutOfRangeException(nameof(dy));
        var result = new Dictionary<string, string>();
        if (dx == 0 && dy == 0) return result;
        if (pointFields != null)
        {
            var p = Points[index];
            if (mask)
            {
                // Screen Y grows downward; sequence Y grows upward.
                result[pointFields[index]] = FormattableString.Invariant(
                    $"{p.X - width / 2d + dx:R} {height / 2d - p.Y - dy:R}");
                return result;
            }
            var center = CenterOffset(pointFields[index], width, height);
            result[pointFields[index]] = FormattableString.Invariant($"{p.X - width / 2d + center.X + dx:R} {p.Y - height / 2d + center.Y + dy:R}");
            return result;
        }
        var (x, y) = Directions[index];
        if (crop)
        {
            // Limit a moving crop edge relative to the opposite edge.
            void Change(string key, double initial, double delta, double opposite)
            {
                if (delta == 0) return;
                double next = Math.Clamp(initial + delta, 0, 1 - opposite);
                if (next != initial) result[key] = next.ToString("R", CultureInfo.InvariantCulture);
            }
            if (x < 0) Change("left_in", left, dx / width, right);
            if (x > 0) Change("right_in", right, -dx / width, left);
            if (y < 0) Change("top_in", top, dy / height, bottom);
            if (y > 0) Change("bottom_in", bottom, -dy / height, top);
        }
        else if (index == 8)
        {
            result["pos_in"] = FormattableString.Invariant($"{position.X + dx:R} {position.Y + dy:R}");
        }
        else if (box)
        {
            // Keep the opposite edge stationary, even when crossing it.
            double w = x == 0 ? extent.X : Math.Clamp(Math.Round(extent.X + x * dx), 1, 131072);
            double h = y == 0 ? extent.Y : Math.Clamp(Math.Round(extent.Y + y * dy), 1, 131072);
            if (w == extent.X && h == extent.Y) return result;
            result["size_in"] = FormattableString.Invariant($"{w:R} {h:R}");
            if (!checker)
                result["pos_in"] = FormattableString.Invariant($"{position.X + x * (w - extent.X) / 2:R} {position.Y + y * (h - extent.Y) / 2:R}");
        }
        else
        {
            // Undo rotation only. Project onto the active local axes, leaving the
            // pivot fixed. A handle coincident with the pivot has no leverage.
            double u = cos * dx + sin * dy, v = cos * dy - sin * dx;
            double ax = x == 0 ? 0 : x * extent.X / 2d - anchor.X;
            double ay = y == 0 ? 0 : y * extent.Y / 2d - anchor.Y;
            double sx = scale.X, sy = scale.Y;
            // A singular matrix makes Quercus bypass the transform entirely.
            const double minimum = 0.0001;
            if (uniform)
            {
                double lengthSquared = ax * ax + ay * ay;
                if (lengthSquared == 0) return result;
                sx = Math.Max(minimum, sx + (ax * u + ay * v) / lengthSquared);
                // The disabled Y input is retained for switching back to independent scale.
            }
            else
            {
                if (ax != 0) sx = Math.Max(minimum, sx + u / ax);
                if (ay != 0) sy = Math.Max(minimum, sy + v / ay);
            }
            if (sx != scale.X || sy != scale.Y)
                result["scale_in"] = FormattableString.Invariant($"{sx:R} {sy:R}");
        }
        return result;
    }
}
