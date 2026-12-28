using Avalonia;

namespace OakEffects;

// The frame and the path stay in world coordinates. Only the control markers
// move to the visible margin, and hit testing uses those same marker centers.
internal static class EdgeHandles
{
    internal static Point[] Layout(Point[] points, Rect view, double inset = 9)
    {
        if (view.Width <= 0 || view.Height <= 0) return points;
        var safe = view.Deflate(Math.Min(inset, Math.Min(view.Width,view.Height)/3));
        var result = (Point[])points.Clone();
        if (points.All(p => safe.Contains(p))) return result;
        var occupied = new HashSet<(int,int)>();
        double step = Math.Max(1,inset*2);
        (int,int) Cell(Point p) => ((int)Math.Round(p.X/step),(int)Math.Round(p.Y/step));
        foreach (var p in points)
            if (safe.Contains(p)) occupied.Add(Cell(p));
        for (int i=0; i<points.Length; i++)
        {
            var p = points[i];
            if (safe.Contains(p)) continue;
            var edge = new Point(Math.Clamp(p.X,safe.Left,safe.Right),Math.Clamp(p.Y,safe.Top,safe.Bottom));
            result[i] = edge;
            if (occupied.Add(Cell(edge))) continue;
            bool vertical = Math.Abs(p.X-edge.X) >= Math.Abs(p.Y-edge.Y);
            for (int n=1;n<=64;n++)
            {
                double delta = ((n+1)/2)*step*(n%2==1 ? 1 : -1);
                var q = edge + (vertical ? new Vector(0,delta) : new Vector(delta,0));
                if (!safe.Contains(q) || !occupied.Add(Cell(q))) continue;
                result[i] = q;
                break;
            }
        }
        return result;
    }
}
