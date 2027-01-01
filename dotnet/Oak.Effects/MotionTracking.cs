using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Text.Json.Nodes;

namespace OakEffects;

internal static class PatchTracker
{
    // Zero-mean normalized correlation rejects flat patches and exposure changes.
    internal static Point? Match(byte[] previous, byte[] next, int w, int h, Point point)
    {
        const int r = 6, n = (2*r+1)*(2*r+1);
        int x=(int)Math.Round(point.X), y=(int)Math.Round(point.Y);
        double Score(int u,int v)
        {
            if (Math.Min(x,u)<r || Math.Min(y,v)<r || Math.Max(x,u)>=w-r || Math.Max(y,v)>=h-r)
                return -2;
            static int Luma(byte[] p,int i) => p[i]+2*p[i+1]+p[i+2];
            double a=0,b=0,aa=0,bb=0,ab=0;
            for(int j=-r;j<=r;j++)
            for(int i=-r;i<=r;i++)
            {
                int s=Luma(previous,4*((y+j)*w+x+i)), t=Luma(next,4*((v+j)*w+u+i));
                a+=s; b+=t; aa+=s*s; bb+=t*t; ab+=s*t;
            }
            double va=n*aa-a*a, vb=n*bb-b*b;
            return Math.Min(va,vb)<n*n*16 ? -2 : (n*ab-a*b)/Math.Sqrt(va*vb);
        }
        double best=-2;
        int dx=0,dy=0;
        for(int j=-16;j<=16;j++)
        for(int i=-16;i<=16;i++)
        {
            double score=Score(x+i,y+j);
            if(score>best || score==best && i*i+j*j<dx*dx+dy*dy)
                (best,dx,dy)=(score,i,j);
        }
        if(best<0.65) return null;
        double Peak(double l,double r) => l<=-1 || r<=-1 || 2*best-l-r<1e-6 ? 0 :
            Math.Clamp((r-l)/(2*(2*best-l-r)),-0.5,0.5);
        int bx=x+dx, by=y+dy;
        return new Point(bx+Peak(Score(bx-1,by),Score(bx+1,by)),by+Peak(Score(bx,by-1),Score(bx,by+1)));
    }
}

public sealed partial class EffectsView
{
    CancellationTokenSource? tracking;

    void TrackMotion(object? sender,RoutedEventArgs args)
    {
        StopTitleSample();
        tracking?.Cancel();
        if(sender is not MenuItem {Tag:string tag} || tag=="cancel") return;
        int count=int.Parse(tag,System.Globalization.CultureInfo.InvariantCulture);
        vm.Playing=false;
        var points=new List<Point>();
        void PickNext()
        {
            vm.Status=L.Format("Pick feature {0} of {1} in the viewer",points.Count+1,count);
            pickingPoint=p =>
            {
                points.Add(p);
                if(points.Count<count) PickNext();
                else TrackFrom(points.ToArray());
            };
            ColorSampleArea.IsVisible=true;
            ColorSampleArea.Focus();
        }
        PickNext();
    }

    async void TrackFrom(Point[] points)
    {
        using var job=new CancellationTokenSource();
        tracking=job;
        try
        {
            long version=vm.Version;
            string scene=vm.SceneKey.ToString();
            int start=vm.Frame,end=vm.LoopEnd,w=vm.Width,h=vm.Height;
            double fps=vm.Fps;
            if(end<=start+1) throw new InvalidOperationException(L.T("Move the playhead before the work area end"));
            string json=vm.Json;
            var files=vm.Bindings;
            int selected=vm.Index;
            Matrix inverse=Matrix.Identity;
            double offset=0;
            int width=w,height=h;
            if(points.Length==4)
            {
                if(vm.Selected?["source"] is not JsonObject src)
                    throw new InvalidOperationException(L.T("Select a layer to pin"));
                var extent=(src.FirstOrDefault().Value as JsonObject)?["size"];
                width=extent?[0]?.GetValue<int>()??w;
                height=extent?[1]?.GetValue<int>()??h;
                inverse=vm.LayerMatrix(selected).Invert();
                offset=vm.Rows[vm.Selection].Start;
                var doc=JsonNode.Parse(json)!;
                doc["root"]!["layers"]![selected]!["enabled"]=false;
                json=doc.ToJsonString();
            }
            var progress=new Progress<int>(i=>{
                if(!closed && tracking==job) vm.Status=L.Format("Tracking frame {0} of {1}",i,end-start);
            });
            var result=await Task.Run(() =>
            {
                using var player=Editor.Player(json,files);
                uint div=w>2560 ? 2u : 1u;
                int rw=(w+(int)div-1)/(int)div,rh=(h+(int)div-1)/(int)div;
                var a=new byte[player.PreviewBytes(div)];
                var b=new byte[a.Length];
                var frames=new List<Point[]>();
                var current=points.Select(p=>new Point(p.X*rw/w,p.Y*rh/h)).ToArray();
                for(int i=start;i<end;i++)
                {
                    job.Token.ThrowIfCancellationRequested();
                    var (n,d)=Editor.Time(i/fps);
                    player.Render(n,d,b,div);
                    if(i>start && current.Length==4) current=PlaneTracker.Follow(a,b,rw,rh,current);
                    else if(i>start)
                        for(int k=0;k<current.Length;k++)
                            current[k]=PatchTracker.Match(a,b,rw,rh,current[k]) ?? throw new InvalidOperationException(L.T("Tracking lost. Pick a distinct feature away from the edge."));
                    frames.Add(current.Select(p=>new Point(p.X*w/rw,p.Y*h/rh)).ToArray());
                    (a,b)=(b,a);
                    ((IProgress<int>)progress).Report(i-start+1);
                }
                return frames;
            },job.Token);
            if(closed || job.IsCancellationRequested || version!=vm.Version || scene!=vm.SceneKey.ToString()) return;
            var tracks=new JsonObject();
            double angle=0;
            for(int i=0;i<result.Count;i++)
            {
                var v=result[i];
                var (n,d)=Editor.Time((start+i)/fps-offset);
                void Key(string id,double value)
                {
                    (tracks[id]??=new JsonArray()).AsArray().Add((JsonNode)new JsonObject {
                        ["time"]=new JsonArray(n,d),["value"]=value,["mode"]="linear" });
                }
                if(v.Length==4)
                {
                    for(int k=0;k<4;k++)
                    {
                        var local=inverse.Transform(v[k]);
                        Key(Corners[k]+"[0]",local.X-(k is 1 or 2 ? width : 0));
                        Key(Corners[k]+"[1]",local.Y-(k>=2 ? height : 0));
                    }
                    continue;
                }
                Key("x",v[0].X); Key("y",v[0].Y);
                if(v.Length==2)
                {
                    var a=points[1]-points[0]; var b=v[1]-v[0];
                    double Length(Point p)=>Math.Sqrt(p.X*p.X+p.Y*p.Y);
                    if(Math.Min(Length(a),Length(b))<2) throw new InvalidOperationException(L.T("Choose two separated points"));
                    var rotation=(Math.Atan2(b.Y,b.X)-Math.Atan2(a.Y,a.X))*180/Math.PI;
                    angle+=Math.IEEERemainder(rotation-angle,360);
                    Key("rotation",angle);
                    Key("scale_x",Length(b)/Length(a)); Key("scale_y",Length(b)/Length(a));
                }
            }
            if(points.Length==4)
            {
                var fx=NewEffect("CornerPin");
                fx["vectors"]=new JsonObject();
                foreach(var id in Corners) fx["vectors"]![id]=new JsonArray(0,0);
                fx["params"]!["perspective_in"]=1;
                fx["curves"]=tracks;
                vm.Edit(ls=>(ls[selected]!["effects"]??=new JsonArray()).AsArray().Add((JsonNode)fx));
            }
            else vm.Add(LayerFactory.Fields(("id",vm.NextId),("name",L.T("Motion track")),("source","null"),("curves",tracks)));
            vm.Status=L.Format("Tracked {0} frames",result.Count);
        }
        catch(OperationCanceledException) { }
        catch(Exception e) { if(!closed && tracking==job) vm.Status=e.Message; }
        finally { if(tracking==job) tracking=null; }
    }
    static readonly string[] Corners=["top_left_in","top_right_in","bottom_right_in","bottom_left_in"];
}
