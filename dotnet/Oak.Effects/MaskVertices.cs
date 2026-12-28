using Avalonia;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class PathCanvas
{
    static Point Mix(Point a, Point b, double t) => a + (Vector)(b-a)*t;

    // Split the same cubic at the same parameter on every key. Subdivision is
    // linear in the control points, so interpolated frames retain their shape.
    static void SplitMask(JsonArray vertices, int i, double t)
    {
        var a = vertices[i]!;
        var b = vertices[(i+1)%vertices.Count]!;
        var p = At(a,0);
        var q = At(b,0);
        var u = p+(Vector)At(a,4);
        var v = q+(Vector)At(b,2);
        var left = Mix(p,u,t);
        var middle = Mix(u,v,t);
        var right = Mix(v,q,t);
        var incoming = Mix(left,middle,t);
        var outgoing = Mix(middle,right,t);
        var point = Mix(incoming,outgoing,t);
        a[4] = left.X-p.X;
        a[5] = left.Y-p.Y;
        b[2] = right.X-q.X;
        b[3] = right.Y-q.Y;
        vertices.Insert(i+1,new JsonArray(point.X,point.Y,incoming.X-point.X,incoming.Y-point.Y,
            outgoing.X-point.X,outgoing.Y-point.Y));
    }

    internal bool InsertMaskPoint(Point cursor)
    {
        if (Motion || DataContext is not Editor vm || version != vm.Version || selection != vm.Selection ||
            frame != vm.Frame || vm.MaskIndex < 0 || layer?["masks"] is not JsonArray masks) return false;
        var mask = outlines.FirstOrDefault(o => o.Path == masks[vm.MaskIndex]);
        if (mask == null || mask.Points.Count >= 4096) return false;
        Point P(int i,int offset=0) => Position(new(mask,i,offset));
        double best = 8;
        int segment = -1;
        double parameter = 0;
        for (int i=0; i<mask.Points.Count-(mask.Closed ? 0 : 1); i++)
        {
            int j = (i+1)%mask.Points.Count;
            var a = P(i);
            var b = P(i,4);
            var c = P(j,2);
            var d = P(j);
            if (((Vector)(a-cursor)).Length < 4 || ((Vector)(d-cursor)).Length < 4) return false;
            if (cursor.X < Math.Min(Math.Min(a.X,b.X),Math.Min(c.X,d.X))-best ||
                cursor.X > Math.Max(Math.Max(a.X,b.X),Math.Max(c.X,d.X))+best ||
                cursor.Y < Math.Min(Math.Min(a.Y,b.Y),Math.Min(c.Y,d.Y))-best ||
                cursor.Y > Math.Max(Math.Max(a.Y,b.Y),Math.Max(c.Y,d.Y))+best) continue;
            double Distance(double t)
            {
                var m = Mix(b,c,t);
                var p = Mix(Mix(Mix(a,b,t),m,t),Mix(m,Mix(c,d,t),t),t);
                return ((Vector)(p-cursor)).Length;
            }
            // Bracket the nearest point in screen space, then refine on the cubic.
            int sample = 0;
            double nearest = Distance(0);
            for (int step=1;step<=32;step++)
            {
                double distance = Distance(step/32d);
                if (distance < nearest) { nearest = distance; sample = step; }
            }
            double lo = Math.Max(0,(sample-1)/32d), hi = Math.Min(1,(sample+1)/32d);
            for (int k=0;k<28;k++)
            {
                double l = (2*lo+hi)/3, r = (lo+2*hi)/3;
                if (Distance(l)<Distance(r)) hi=r; else lo=l;
            }
            double t = (lo+hi)/2;
            double error = Distance(t);
            if (error >= best || t is < .00001 or > .99999) continue;
            best = error;
            parameter = t;
            segment = i;
        }
        if (segment < 0) return false;
        try
        {
            vm.Edit(layers =>
            {
                var keys = layers[vm.Index]!["masks"]![vm.MaskIndex]!["keys"]!.AsArray();
                foreach (var key in keys) SplitMask(key!["vertices"]!.AsArray(),segment,parameter);
            });
            return true;
        }
        catch (Exception ex) { vm.Status = ex.Message; return false; }
    }
}
