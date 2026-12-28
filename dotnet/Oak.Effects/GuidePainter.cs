using Avalonia;

namespace OakEffects;

internal static class GuidePainter
{
    internal static void Paint(float[] pixels, int stride, int left, int top, int width, int height,
        float white, int unit, Point[] points, Point[] markers, bool closed, bool transform = false)
    {
        // Clip the handle footprint against the raster before writing pixels.
        void Box(int x, int y, int radius, float value)
        {
            for (int v = Math.Max(0, y - radius); v <= Math.Min(height - 1, y + radius); v++)
            for (int u = Math.Max(0, x - radius); u <= Math.Min(width - 1, x + radius); u++)
            {
                int at = ((v + top) * stride + u + left) * 4;
                pixels[at] = pixels[at + 1] = pixels[at + 2] = value;
                pixels[at + 3] = 1;
            }
        }
        // Bound work even for imported projects with extreme scales.
        int perimeter = closed ? points.Length : Math.Min(8, points.Length);
        int segments = closed ? perimeter : perimeter == 4 ? 4 : perimeter < 8 ? perimeter - 1 : 8;
        for (int i = 0; i < segments + (transform ? 1 : 0); i++)
        {
            var a = points[i == segments ? 1 : i];
            var delta = points[i == segments ? 10 : (i + 1) % perimeter] - a;
            int steps = Math.Clamp((int)Math.Ceiling(double.Hypot(delta.X, delta.Y)), 1, 4 * Math.Max(width, height));
            for (int j = 0; j < steps; j++)
            {
                var p = a + delta * ((double)j / steps);
                if (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height) continue;
                Box((int)p.X, (int)p.Y, unit / 2, j / (5 * unit) % 2 == 0 ? white : 0);
            }
        }
        for (int i=0; i<markers.Length; i++)
        {
            var point = markers[i];
            if (point.X < 0 || point.Y < 0 || point.X >= width || point.Y >= height) continue;
            Box((int)point.X, (int)point.Y, 6 * unit, 0);
            Box((int)point.X, (int)point.Y, 5 * unit, white);
            if (point != points[i]) Box((int)point.X,(int)point.Y,2 * unit,0);
        }
        if (transform)
        {
            foreach (int i in new[] { 9, 10 })
            {
                int x = (int)markers[i].X, y = (int)markers[i].Y;
                if (x < 0 || y < 0 || x >= width || y >= height) continue;
                Box(x,y,3 * unit,0);
                if (i == 9) Box(x,y,unit,white);
            }
        }
    }
}
