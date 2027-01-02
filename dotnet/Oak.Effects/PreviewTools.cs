using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class EffectsView
{
    void GuideChange(object? sender,RoutedEventArgs e)
    {
        Handles.SnapPixels=Paths.SnapPixels=PixelSnap.IsChecked==true;
        Request();
    }

    // Decorate only the display copy. The sampler and exported composition keep their original alpha.
    void Guides(int width,int height,float[]? plane,byte[]? image,bool pq)
    {
        float white=pq ? .50808f : 1;
        void Dot(int x,int y)
        {
            if (x<0 || y<0 || x>=width || y>=height) return;
            int i=(y*width+x)*4;
            if (plane!=null) {plane[i]=0;plane[i+1]=plane[i+2]=white;plane[i+3]=1;}
            if (image!=null) {image[i]=0;image[i+1]=image[i+2]=image[i+3]=255;}
        }
        void Box(int left,int top,int right,int bottom)
        {
            for(int x=left;x<=right;x++) {Dot(x,top);Dot(x,bottom);}
            for(int y=top;y<=bottom;y++) {Dot(left,y);Dot(right,y);}
        }
        if (Checker.IsChecked==true)
            for(int y=0;y<height;y++)
            for(int x=0;x<width;x++)
            {
                int i=(y*width+x)*4;
                float gray=((x/12+y/12)&1)==0 ? .28f : .45f;
                if (plane!=null && plane[i+3]<1)
                {
                    float a=Math.Clamp(plane[i+3],0,1);
                    for(int c=0;c<3;c++) plane[i+c]=plane[i+c]*a+gray*white*(1-a);
                    plane[i+3]=1;
                }
                if (image!=null && image[i+3]<255)
                {
                    float a=image[i+3]/255f;
                    for(int c=0;c<3;c++) image[i+c]=(byte)(image[i+c]*a+gray*255*(1-a));
                    image[i+3]=255;
                }
            }
        if (SafeFrames.IsChecked==true)
            foreach(int n in new[]{10,20}) Box(width/n,height/n,width-1-width/n,height-1-height/n);
        if (Rulers.IsChecked==true)
        {
            int step=Math.Max(1,10/(int)vm.Divider);
            for(int i=0;i*step<Math.Max(width,height);i++)
                for(int j=0;j<(i%10==0?14:i%5==0?9:4);j++) {Dot(i*step,j);Dot(j,i*step);}
        }
        if (CrossGuide.IsChecked==true)
        {
            int x=(int)((GuideX.Value??50)*(width-1)/100);
            int y=(int)((GuideY.Value??50)*(height-1)/100);
            Box(x,0,x,height-1);
            Box(0,y,width-1,y);
        }
    }

    void BeginMask(object? sender,RoutedEventArgs args)
    {
        vm.Playing=false;
        Paths.Motion=false;
        PathToggle.IsChecked=Paths.IsVisible=true;
        Paths.UpdateLayout();
        Paths.Refresh();
        Paths.StartPen();
        vm.Status=L.T("Click vertices · Close at the first point · Enter for an open stroke · Esc cancels");
    }
}

public sealed partial class PathCanvas
{
    Matrix? layerScreen;
    internal bool SnapPixels;
    List<Point>? penPoints;
    internal void StartPen()
    {
        Focusable=true;
        Focus();
        penPoints=[];
        InvalidateVisual();
    }
    void EndPen(bool closed)
    {
        if (penPoints is not {} path || path.Count<(closed?3:2) || DataContext is not Editor vm ||
            vm.Selection!=selection || vm.Version!=version || layerScreen is not {} transform) return;
        var vertices=new JsonArray();
        foreach (var point in path)
        {
            var v=transform.Invert().Transform(point);
            vertices.Add((JsonNode)new JsonArray(SnapPixels?Math.Round(v.X):v.X,SnapPixels?Math.Round(v.Y):v.Y,0,0,0,0));
        }
        penPoints=null;
        try
        {
            vm.Edit(ls=>{
                var masks=(ls[vm.Index]!["masks"]??=new JsonArray()).AsArray();
                masks.Add((JsonNode)new JsonObject {["closed"]=closed,["stroke"]=closed?0:8,["keys"]=new JsonArray(
                    new JsonObject {["time"]=new JsonArray(0,1),["vertices"]=vertices})});
            });
            vm.MaskIndex=vm.MaskNames.Length-1;
            vm.Status="Ready";
        }
        catch(Exception ex){vm.Status=ex.Message;}
        InvalidateVisual();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (penPoints==null) {base.OnKeyDown(e);return;}
        if (e.Key==Key.Enter) EndPen(false);
        else if (e.Key==Key.Escape) penPoints=null;
        else if (e.Key==Key.Back && penPoints.Count>0) penPoints.RemoveAt(penPoints.Count-1);
        else return;
        InvalidateVisual();
        e.Handled=true;
    }
    bool PenPress(PointerPressedEventArgs e)
    {
        var p=e.GetPosition(this);
        if (penPoints!=null)
        {
            Focus();
            if (penPoints.Count>=3 && ((Vector)(p-penPoints[0])).Length<9) EndPen(true);
            else if (penPoints.Count<4096) penPoints.Add(p);
            InvalidateVisual();
            return true;
        }
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed || Motion) return false;
        foreach(var (handle,marker) in PathMarkers())
        {
            if (handle.Offset!=0 || ((Vector)(marker-p)).Length>8) continue;
            var points=handle.Shape.Points;
            int i=handle.Vertex;
            var v=points[i]!;
            var tangent=(At(points[(i+1)%points.Count]!,0)-At(points[(i+points.Count-1)%points.Count]!,0))/6;
            if (At(v,2)!=default || At(v,4)!=default) tangent=default;
            v[2]=-tangent.X;v[3]=-tangent.Y;v[4]=tangent.X;v[5]=tangent.Y;
            active=handle;
            Commit();
            return true;
        }
        return false;
    }
}
