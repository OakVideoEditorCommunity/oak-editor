using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Oak.Application;

namespace OakEffects;

public sealed partial class Editor
{
    JsonNode? measuredText;
    int measuredFrame;
    Rect ink;

    internal Rect TextInk()
    {
        var text = Selected!["source"]!["text"]!;
        int frame = text["animator"] == null ? -1 : Frame;
        if (measuredText != text || measuredFrame != frame)
        {
            var (n,d) = Time(Frame/Fps);
            var bounds = sampling!.TextBounds(Index,n,d);
            ink = new Rect(bounds.X,bounds.Y,bounds.Width,bounds.Height);
            measuredText = text;
            measuredFrame = frame;
        }
        return ink;
    }

    internal Matrix ParentMatrix()
    {
        if (Selected?["parent"] is not { } parent) return Matrix.Identity;
        int index = Layers.ToList().FindIndex(l => l!["id"]!.ToString() == parent.ToString());
        return LayerMatrix(index);
    }

    internal Matrix LayerMatrix(int index)
    {
        if (index < 0 || sampling == null || sampleVersion != Version) return default;
        var (n,d) = Time(Frame/Fps);
        var m = JsonNode.Parse(sampling.Transforms(n,d))![index]![1]!;
        double At(int i,int j) => m[i]![j]!.GetValue<double>();
        return new(At(0,0),At(1,0),At(0,1),At(1,1),At(0,2),At(1,2));
    }

    internal void WriteTransform(JsonArray layers, Dictionary<string,double> values)
    {
        if (LinkScale && (values.ContainsKey("scale_x") || values.ContainsKey("scale_y")))
        {
            var x=TransformRows[2];
            var y=TransformRows[3];
            if (!x.Editable || !y.Editable) throw new InvalidOperationException(L.T("Controlled by an expression"));
            double sx=x.Initial/100, sy=y.Initial/100;
            bool horizontal=values.ContainsKey("scale_x") && (!values.ContainsKey("scale_y") ||
                Math.Abs(values["scale_x"]-sx)>=Math.Abs(values["scale_y"]-sy));
            double v=values[horizontal?"scale_x":"scale_y"];
            double old=horizontal?sx:sy;
            values[horizontal?"scale_y":"scale_x"]=old==0 ? v : v*(horizontal?sy:sx)/old;
        }
        foreach (var (id,value) in values)
            WriteProperty(layers[Index]!,id,value);
    }
}

public sealed class TransformCanvas : Control
{
    internal event Action? Changed;
    Editor Vm => (Editor)DataContext!;
    sealed record Pose(int W,int H,Point Position,Point Anchor,double Sx,double Sy,double Angle,Matrix Parent,Point Offset)
    {
        public Point[] Points()
        {
            static string Pair(double x,double y) => FormattableString.Invariant($"{x:R} {y:R}");
            var handles = new EffectHandles("transform",W,H,new Dictionary<string,string>
            {
                ["pos_in"]=Pair(Position.X-W/2d,Position.Y-H/2d),
                ["anchor_in"]=Pair(Anchor.X-Offset.X-W/2d,Anchor.Y-Offset.Y-H/2d),
                ["scale_in"]=Pair(Sx,Sy), ["uniform_scale_in"]="false",
                ["rot_in"]=Angle.ToString("R",CultureInfo.InvariantCulture)
            },(W,H));
            return handles.Points.Select(p => new Point(p.X,p.Y)).ToArray();
        }
        public Point Rotate(Point p, int sign = 1) =>
            Matrix.CreateRotation(sign*Angle*Math.PI/180).Transform(p);
        public Pose Drag(int index,Point from,Point to,bool uniform)
        {
            var delta = to-from;
            if (index == 8) return this with { Position=Position+delta };
            if (index == 10)
            {
                double Direction(Point p) => Math.Atan2(p.Y-Position.Y,p.X-Position.X);
                return this with { Angle=Angle+Math.IEEERemainder((Direction(to)-Direction(from))*180/Math.PI,360) };
            }
            var local = Rotate(delta,-1);
            if (index == 9)
                return Sx == 0 || Sy == 0 ? this : this with
                {
                    Anchor=Anchor+new Point(local.X/Sx,local.Y/Sy), Position=Position+delta
                };
            int x = index is 0 or 6 or 7 ? -1 : index is 2 or 3 or 4 ? 1 : 0;
            int y = index is 0 or 1 or 2 ? -1 : index is 4 or 5 or 6 ? 1 : 0;
            double dx = x*local.X/W, dy = y*local.Y/H;
            if (uniform && Sx != 0 && Sy != 0)
            {
                double factor = Math.Abs(dx/Sx) > Math.Abs(dy/Sy) ? dx/Sx : dy/Sy;
                dx = Sx*factor;
                dy = Sy*factor;
            }
            // Keep the opposite corner (or opposite edge midpoint) fixed.
            var shift = Rotate(new((Anchor.X-Offset.X-W*(1-x)/2d)*dx,(Anchor.Y-Offset.Y-H*(1-y)/2d)*dy));
            return this with { Position=Position+shift, Sx=Sx+dx, Sy=Sy+dy };
        }
        public Dictionary<string,double> Changes(Pose next)
        {
            var values = new Dictionary<string,double>();
            void Add(string id,double old,double value)
            {
                if (Math.Abs(old-value)>1e-8) values[id]=value;
            }
            Add("x",Position.X,next.Position.X);
            Add("y",Position.Y,next.Position.Y);
            Add("anchor_x",Anchor.X,next.Anchor.X);
            Add("anchor_y",Anchor.Y,next.Anchor.Y);
            Add("scale_x",Sx,next.Sx);
            Add("scale_y",Sy,next.Sy);
            Add("rotation",Angle,next.Angle);
            return values;
        }
    }

    Pose? Read()
    {
        if (DataContext is not Editor vm || vm.Playing || !vm.HasLayer ||
            vm.Selected!["source"] is not JsonObject src || src.FirstOrDefault().Value is not JsonObject source ||
            (source["size"] ?? (src["branch"] != null ? new JsonArray(vm.Width,vm.Height) : null)) is not JsonArray size || size.Count != 2 || vm.TransformRows.Length == 0) return null;
        var row = vm.Rows[vm.Selection];
        if (vm.LocalTime < 0 || vm.Frame/vm.Fps >= row.End) return null;
        var parent = vm.ParentMatrix();
        if (!parent.HasInverse) return null;
        double Value(string id)
        {
            var c = vm.TransformRows.Single(c => c.Spec.Id == id);
            return c.Initial/c.Spec.Factor;
        }
        var rect = new Rect(0,0,int.Parse(size[0]!.ToString()),int.Parse(size[1]!.ToString()));
        if (vm.IsVector) rect = PathCanvas.VectorInk(vm, source, rect);
        if (vm.IsText)
        {
            try { rect = vm.TextInk(); }
            catch (System.IO.InvalidDataException) { /* Older Quercus versions only expose the layout box. */ }
        }
        return new((int)rect.Width,(int)rect.Height,
            new(Value("x"),Value("y")),new(Value("anchor_x"),Value("anchor_y")),
            Value("scale_x"),Value("scale_y"),Value("rotation"),parent,rect.Position);
    }

    bool Writable(Dictionary<string,double> values)
    {
        if (!Vm.TransformRows.Any(c => !c.Editable && values.ContainsKey(c.Spec.Id))) return true;
        Vm.Status=L.T("Controlled by an expression");
        return false;
    }

    internal void Center(bool horizontal)
    {
        if (Read() is not { } pose) return;
        var center = pose.Points()[8];
        var world = pose.Parent.Transform(center);
        var target = horizontal ? new Point(Vm.Width/2d,world.Y) : new Point(world.X,Vm.Height/2d);
        var next = pose with { Position=pose.Position+(pose.Parent.Invert().Transform(target)-center) };
        Commit(pose.Changes(next));
    }

    void Commit(Dictionary<string,double> values)
    {
        if (values.Count == 0 || !Writable(values)) return;
        try { Vm.EditParameters(ls => Vm.WriteTransform(ls,values)); }
        catch (Exception ex) { Vm.Status=ex.Message; }
    }

    Matrix View
    {
        get
        {
            double scale = Math.Min(Bounds.Width/Vm.Width,Bounds.Height/Vm.Height);
            return Matrix.CreateScale(scale,scale)*Matrix.CreateTranslation(
                (Bounds.Width-scale*Vm.Width)/2,(Bounds.Height-scale*Vm.Height)/2);
        }
    }

    Point[] Screen(Pose pose)
    {
        var matrix = pose.Parent*View;
        var points = pose.Points().Select(matrix.Transform).ToArray();
        var dir = points[1]-points[8];
        var arm = dir*(26/Math.Max(1,double.Hypot(dir.X,dir.Y)));
        var knob = points[1]+arm;
        if (!new Rect(Bounds.Size).Deflate(7).Contains(knob)) knob=points[1]-arm;
        return [..points,matrix.Transform(pose.Position),knob];
    }

    Point[] Markers(Point[] points) => EdgeHandles.Layout(points,
        new Rect(View.Transform(default(Point)), View.Transform(new Point(Vm.Width,Vm.Height))));

    sealed record Gesture(Pose Start,int Handle,Point From,Matrix Inverse,JsonObject Layer,int Frame,long Version);
    Gesture? drag;
    Pose? current;
    internal string? PreviewJson { get; private set; }
    internal void Refresh()
    {
        if (drag is { } g && (!IsVisible || Vm.Playing || Vm.Selected != g.Layer || Vm.Frame != g.Frame || Vm.Version != g.Version))
            Finish(false);
        InvalidateVisual();
    }

    internal void Paint(float[] pixels,int width,int height,bool pq)
    {
        if (!IsVisible || Bounds.Width <= 0 || Bounds.Height <= 0 || (current ?? Read()) is not { } pose) return;
        var inverse = View.Invert();
        var raw = Screen(pose);
        Point Pixel(Point p)
        {
            var q = inverse.Transform(p);
            return new Point(q.X*(width-1)/Vm.Width,q.Y*(height-1)/Vm.Height);
        }
        GuidePainter.Paint(pixels,width,0,0,width,height,pq ? .50808f : 1f,
            Math.Clamp((int)Math.Round(width/(Vm.Width*View.M11)),1,8),raw.Select(Pixel).ToArray(),Markers(raw).Select(Pixel).ToArray(),false,true);
    }

    public override void Render(DrawingContext dc)
    {
        if ((current ?? Read()) is not { } pose) return;
        dc.FillRectangle(Brushes.Transparent,new Rect(Bounds.Size));
        var p = Screen(pose);
        foreach (var pen in new[] { new Pen(Brushes.Black,2),new Pen(Brushes.White,1,dashStyle:DashStyle.Dash) })
        {
            for (int i=0;i<8;i++) dc.DrawLine(pen,p[i],p[(i+1)%8]);
            dc.DrawLine(pen,p[1],p[10]);
        }
        var original = p;
        p = Markers(p);
        for (int i=0;i<9;i++) dc.DrawRectangle(Brushes.White,new Pen(Brushes.Black),new Rect(p[i]-new Point(5,5),new Size(10,10)));
        for (int i=0;i<9;i++)
            if (original[i] != p[i]) dc.DrawEllipse(Brushes.Black,null,p[i],2,2);
        dc.DrawEllipse(Brushes.Black,new Pen(Brushes.White,2),p[9],4,4);
        dc.DrawEllipse(Brushes.White,new Pen(Brushes.Black),p[10],5,5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Read() is not { } pose) return;
        var point=e.GetPosition(this);
        var points=Markers(Screen(pose));
        int index=-1;
        double best=9;
        for (int i=0;i<points.Length;i++)
        {
            double distance = ((Vector)(points[i]-point)).Length;
            if (distance < best) { best=distance; index=i; }
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) index=9;
        if (index<0)
        {
            var local=pose.Rotate((pose.Parent*View).Invert().Transform(point)-pose.Position,-1);
            if (!new Rect(pose.Offset,new Size(pose.W,pose.H)).Contains(pose.Anchor+new Point(local.X/pose.Sx,local.Y/pose.Sy))) return;
            index=8;
        }
        Begin(index,point);
        Focus();
        e.Pointer.Capture(this);
        e.Handled=true;
    }

    internal void Begin(int index,Point point)
    {
        if (Read() is not { } pose || !(pose.Parent*View).HasInverse) return;
        var inverse=(pose.Parent*View).Invert();
        drag=new(pose,index,inverse.Transform(point),inverse,Vm.Selected!,Vm.Frame,Vm.Version);
    }

    internal bool SnapPixels;
    internal void MoveTo(Point point,bool uniform)
    {
        if (drag is not { } g) return;
        var next=g.Start.Drag(g.Handle,g.From,g.Inverse.Transform(point),uniform);
        if (SnapPixels && g.Handle==8) next=next with { Position=new Point(Math.Round(next.Position.X),Math.Round(next.Position.Y)) };
        var values=g.Start.Changes(next);
        if (!Writable(values)) return;
        var doc=JsonNode.Parse(Vm.Json)!;
        Vm.WriteTransform(doc["root"]!["layers"]!.AsArray(),values);
        PreviewJson=doc.ToJsonString();
        current=next;
        foreach (var c in Vm.TransformRows)
            if (c.Spec.Id is "x" or "y" or "scale_x" or "scale_y" or "rotation" or "anchor_x" or "anchor_y")
                c.Value=(values.TryGetValue(c.Spec.Id,out var v) ? v*c.Spec.Factor : c.Initial).ToString("0.####",CultureInfo.InvariantCulture);
        InvalidateVisual();
        Changed?.Invoke();
    }

    internal void Finish(bool apply)
    {
        if (drag is not { } g) return;
        var next=current;
        drag=null;
        current=null;
        PreviewJson=null;
        if (Vm.Selected==g.Layer && Vm.Frame==g.Frame && Vm.Version==g.Version)
        {
            foreach (var c in Vm.TransformRows.Where(c => c.Spec.Id is not ("opacity" or "source_time"))) c.Value=c.Initial.ToString("0.####",CultureInfo.InvariantCulture);
            if (apply && next != null) Commit(g.Start.Changes(next));
        }
        InvalidateVisual();
        Changed?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (drag == null) return;
        MoveTo(e.GetPosition(this),e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Handled=true;
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (drag == null) return;
        Finish(true);
        e.Pointer.Capture(null);
        e.Handled=true;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => Finish(false);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (drag != null && e.Key == Key.Escape) { Finish(false); e.Handled=true; }
    }
}
