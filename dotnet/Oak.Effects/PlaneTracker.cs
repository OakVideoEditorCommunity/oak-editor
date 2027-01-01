using Avalonia;
namespace OakEffects;

// Fit in centred, normalized image coordinates. A patch can fail independently
// without losing the whole plane when a foreground object crosses the region.
internal static class PlaneTracker
{
    internal static Point[] Follow(byte[] a,byte[] b,int w,int h,Point[] corners)
    {
        var pairs=new List<(Point from,Point to)>();
        static Point Mix(Point p,Point q,double t)=>p+(q-p)*t;
        for(int y=0;y<5;y++)
        for(int x=0;x<5;x++)
        {
            var p=Mix(Mix(corners[0],corners[1],x/4d),Mix(corners[3],corners[2],x/4d),y/4d);
            var sample=new Point(Math.Round(p.X),Math.Round(p.Y));
            if(PatchTracker.Match(a,b,w,h,sample) is Point q) pairs.Add((sample,q));
        }
        return Fit(pairs,corners);
    }

    internal static Point[] Fit(List<(Point from,Point to)> pairs,Point[] corners)
    {
        static double Square(Point p)=>p.X*p.X+p.Y*p.Y;
        var center=new Point(corners.Average(p=>p.X),corners.Average(p=>p.Y));
        var scale=Math.Sqrt(corners.Max(p=>Square(p-center)));
        if(scale<6 || pairs.Count<6) throw Lost();
        Point Normalize(Point p)=>(p-center)/scale;
        // Least squares for eight homography coefficients, fixing H[2,2] to one.
        double[]? Solve(IEnumerable<int> indices)
        {
            double[,] rows=new double[8,9];
            void Accumulate(ReadOnlySpan<double> v)
            {
                for(int i=0;i<8;i++)
                for(int j=0;j<9;j++) rows[i,j]+=v[i]*v[j];
            }
            foreach(int k in indices)
            {
                var p=Normalize(pairs[k].from);
                var q=Normalize(pairs[k].to);
                Accumulate([p.X,p.Y,1,0,0,0,-p.X*q.X,-p.Y*q.X,q.X]);
                Accumulate([0,0,0,p.X,p.Y,1,-p.X*q.Y,-p.Y*q.Y,q.Y]);
            }
            for(int i=0;i<8;i++)
            {
                int pivot=i;
                for(int k=i+1;k<8;k++)
                    if(Math.Abs(rows[k,i])>Math.Abs(rows[pivot,i])) pivot=k;
                if(Math.Abs(rows[pivot,i])<1e-10) return null;
                for(int j=i;j<9;j++) (rows[i,j],rows[pivot,j])=(rows[pivot,j],rows[i,j]);
                var factor=rows[i,i];
                for(int j=i;j<9;j++) rows[i,j]/=factor;
                for(int k=0;k<8;k++)
                {
                    if(k==i) continue;
                    var weight=rows[k,i];
                    for(int j=i;j<9;j++) rows[k,j]-=weight*rows[i,j];
                }
            }
            return Enumerable.Range(0,8).Select(i=>rows[i,8]).ToArray();
        }
        Point Project(Point pt,double[] m)
        {
            var p=Normalize(pt);
            double d=1+m[6]*p.X+m[7]*p.Y;
            if(d<1e-5) return new(double.NaN,double.NaN);
            return center+new Point(m[0]*p.X+m[1]*p.Y+m[2],m[3]*p.X+m[4]*p.Y+m[5])*(scale/d);
        }
        var random=new Random(17);
        var indices=Enumerable.Range(0,pairs.Count).ToArray();
        int[] best=[];
        for(int k=0;k<96;k++)
        {
            random.Shuffle(indices);
            if(Solve(indices.Take(4)) is not {} m) continue;
            var good=indices.Where(i=>Square(Project(pairs[i].from,m)-pairs[i].to)<4).ToArray();
            if(good.Length>best.Length) best=good;
            if(best.Length==pairs.Count) break;
        }
        if(best.Length<Math.Max(6,pairs.Count/2) || Solve(best) is not {} fit) throw Lost();
        var output=corners.Select(p=>Project(p,fit)).ToArray();
        for(int i=0;i<4;i++)
            if(!(Square(output[i]-corners[i])<32*32)) throw Lost();
        return output;
    }

    static InvalidOperationException Lost()=>new(L.T("Tracking lost. Pick a distinct feature away from the edge."));
}
