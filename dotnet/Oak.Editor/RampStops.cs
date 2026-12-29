using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;

// Slots keep stable parameter IDs even when a handle crosses another one.
internal sealed class RampStops : StackPanel
{
    internal const int Count = 8;
    internal static string Position(int i) => $"stop{i}_pos_in";
    internal static string ColorKey(int i) => $"stop{i}_color_in";
    internal static bool IsSlot(string key) => key.StartsWith("stop",StringComparison.Ordinal) &&
        (key.EndsWith("_pos_in",StringComparison.Ordinal) || key.EndsWith("_color_in",StringComparison.Ordinal));
    internal sealed record Stop(int Slot, double At, RgbaColor Color);
    readonly List<Stop> stops;
    readonly int mode;
    readonly Action<int,double,RgbaColor?> save;
    readonly Strip strip;
    readonly StackPanel rows = new() { Spacing=3 };
    readonly Button add = new() { HorizontalAlignment=HorizontalAlignment.Stretch };
    readonly Action<ParameterColorPicker,Action<RgbaColor>> sample;

    readonly Func<Stop,bool,Button>? keyButton;
    internal RampStops(List<Stop> data, int mode, Action<int,double,RgbaColor?> save,
        Action<ParameterColorPicker,Action<RgbaColor>> sample, Func<Stop,bool,Button>? keyButton=null)
    {
        this.keyButton=keyButton;
        stops=data;
        this.mode=mode;
        this.save=save;
        this.sample=sample;
        Spacing=4;
        strip=new Strip(this) { Height=38, ClipToBounds=true };
        ToolTip.SetTip(strip,Labels.Translate("ramp.stops.hint","Click to add a stop. Drag a handle to move it."));
        Children.Add(strip);
        Children.Add(rows);
        add.Content=Labels.Translate("ramp.stops.add","+ Color stop");
        add.Click+=(_,_)=>{
            var points=Ordered();
            var gap=points.Zip(points.Skip(1)).MaxBy(pair=>pair.Second.At-pair.First.At);
            Insert((gap.First.At+gap.Second.At)/2);
        };
        Children.Add(add);
        Refresh();
    }

    internal void Endpoint(int slot,RgbaColor color)
    {
        int i=stops.FindIndex(s=>s.Slot==slot);
        stops[i]=stops[i] with { Color=color };
        strip.InvalidateVisual();
    }

    Stop[] Ordered()
    {
        var sorted=stops.OrderBy(s=>s.At).ToArray();
        if (mode==2) sorted[^1]=sorted[^1] with { Color=sorted[^2].Color with { A=0 } };
        return sorted;
    }

    static RgbaColor Interpolate(Stop[] points,double at)
    {
        int i=1;
        while (i<points.Length-1 && points[i].At<at) i++;
        var a=points[i-1]; var b=points[i];
        double t=(at-a.At)/Math.Max(1e-9,b.At-a.At);
        double Mix(double x,double y)=>x+(y-x)*t;
        return new(Mix(a.Color.R,b.Color.R),Mix(a.Color.G,b.Color.G),Mix(a.Color.B,b.Color.B),Mix(a.Color.A,b.Color.A));
    }

    internal void Insert(double at)
    {
        int slot=Enumerable.Range(0,Count).FirstOrDefault(i=>stops.All(s=>s.Slot!=i),-1);
        if (slot<0 || !Valid(slot,at)) return;
        var stop=new Stop(slot,at,Interpolate(Ordered(),at));
        stops.Add(stop);
        Refresh();
        save(slot,at,stop.Color);
    }

    bool Valid(int slot,double at)=>at>0 && at<1 && stops.All(s=>s.Slot==slot || Math.Abs(s.At-at)>.00001);
    internal void MoveStop(int slot,double at)
    {
        if (!Valid(slot,at)) { Refresh(); return; }
        int i=stops.FindIndex(s=>s.Slot==slot);
        stops[i]=stops[i] with { At=at };
        Refresh();
        save(slot,at,null);
    }

    internal void RemoveStop(int slot)
    {
        stops.RemoveAll(s=>s.Slot==slot);
        Refresh();
        save(slot,-1,null);
    }

    void Refresh()
    {
        strip.InvalidateVisual();
        rows.Children.Clear();
        add.IsEnabled=stops.Count<Count+2;
        foreach (var stop in Ordered().Where(s=>s.Slot>=0))
        {
            var picker=new ParameterColorPicker(stop.Color,Labels.Translate("node.ramp.edit_color","Edit color")) { EyedropperEnabled=true };
            void Apply(RgbaColor color)
            {
                if (!picker.IsEffectivelyVisible) return;
                Endpoint(stop.Slot,color);
                save(stop.Slot,stop.At,color);
            }
            picker.ColorCommitted+=Apply;
            picker.EyedropperRequested+=()=>sample(picker,Apply);
            var field=new TextBox { Width=70, Text=(stop.At*100).ToString("0.###",CultureInfo.InvariantCulture) };
            ToolTip.SetTip(field,Labels.Translate("ramp.stops.position","Position (%) · Enter to apply"));
            field.KeyDown+=(_,e)=>{
                if (e.Key!=Key.Enter) return;
                e.Handled=true;
                if (double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double percent))
                    MoveStop(stop.Slot,percent/100);
            };
            var remove=new Button { Content="×" };
            ToolTip.SetTip(remove,Labels.Translate("ramp.stops.remove","Delete stop"));
            remove.Click+=(_,_)=>RemoveStop(stop.Slot);
            var row=new WrapPanel { Orientation=Orientation.Horizontal };
            row.Children.Add(picker);
            if (keyButton!=null) row.Children.Add(keyButton(stop,true));
            row.Children.Add(field);
            row.Children.Add(new TextBlock { Text="%", VerticalAlignment=VerticalAlignment.Center });
            if (keyButton!=null) row.Children.Add(keyButton(stop,false));
            row.Children.Add(remove);
            rows.Children.Add(row);
        }
    }

    sealed class Strip(RampStops owner) : Control
    {
        Stop? drag;
        double at;
        double WidthPx=>Math.Max(1,Bounds.Width-12);
        double Location(PointerEventArgs e)=>Math.Clamp((e.GetPosition(this).X-6)/WidthPx,.001,.999);
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled=true;
            at=Location(e);
            drag=owner.stops.Where(s=>s.Slot>=0 && Math.Abs(s.At-at)*WidthPx<7).MinBy(s=>Math.Abs(s.At-at));
            if (drag==null) owner.Insert(at);
            else e.Pointer.Capture(this);
        }
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (drag==null) return;
            at=Location(e);
            InvalidateVisual();
        }
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            drag=null;
            InvalidateVisual();
            base.OnPointerCaptureLost(e);
        }
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (drag is not {} selected) return;
            e.Handled=true;
            drag=null;
            e.Pointer.Capture(null);
            owner.MoveStop(selected.Slot,Location(e));
        }
        public override void Render(DrawingContext dc)
        {
            dc.FillRectangle(Brushes.Transparent,new Rect(Bounds.Size));
            var points=owner.Ordered();
            if (drag!=null)
                points=points.Select(s=>s.Slot==drag.Slot ? s with { At=at } : s).OrderBy(s=>s.At).ToArray();
            var brush=new LinearGradientBrush { StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),
                EndPoint=new RelativePoint(1,0,RelativeUnit.Relative) };
            static byte Byte(double v)=>(byte)Math.Round(Math.Clamp(v,0,1)*255);
            foreach (var s in points)
            {
                var c=s.Color;
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(Byte(c.A),Byte(c.R),Byte(c.G),Byte(c.B)),s.At));
                dc.DrawEllipse(Brushes.White,new Pen(Brushes.Black,1),new Point(6+WidthPx*s.At,30),5,5);
            }
            dc.FillRectangle(brush,new Rect(6,2,WidthPx,21));
        }
    }
}
