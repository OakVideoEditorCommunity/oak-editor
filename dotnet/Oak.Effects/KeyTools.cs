using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    internal void KeyMode(int mode)
    {
        if (Marked.Count==0) { Interpolation(mode); return; }
        EditParameters(ls=>{
            foreach(var (row,id,time) in Marked)
            {
                var keys=Curve(ls[ls.Count-row-1]!,id);
                int i=keys.IndexOf(keys.First(k=>Seconds(k!["time"]!)==time));
                var key=keys[i]!;
                key["mode"]=ModeIds[mode];
                if(mode!=2) continue;
                foreach(int sign in new[]{-1,1})
                    if(i+sign>=0 && i+sign<keys.Count)
                        key[sign<0?"incoming":"outgoing"]??=new JsonArray((Seconds(keys[i+sign]!["time"]!)-time)/3,0);
            }
        });
    }
}

public sealed partial class EffectsView
{
    async void EditVelocity(bool incoming)
    {
        if (!vm.OnKey || vm.KeysOf(vm.ActiveId) is not {} track) return;
        int i=track.ToList().FindIndex(k=>Math.Round((Editor.Seconds(k!["time"]!)+vm.Rows[vm.Selection].Start)*vm.Fps)==vm.Frame);
        int j=i+(incoming?-1:1);
        if (i<0 || j<0 || j>=track.Count) { vm.Status=L.T("No adjacent key"); return; }
        var key=track[i]!;
        string side=incoming?"incoming":"outgoing";
        double t=Editor.Seconds(key["time"]!),gap=Editor.Seconds(track[j]!["time"]!)-t;
        double dt=gap/3,slope=(Editor.Scalar(track[j]!["value"])-Editor.Scalar(key["value"]))/gap;
        if (key[side] is JsonArray h && Editor.Scalar(h[0])!=0)
        {
            dt=Editor.Scalar(h[0]);
            slope=Editor.Scalar(h[1])/dt;
        }
        var factor=vm.SelectedChannel.Spec.Factor;
        var state=(vm.Version,vm.Selection,vm.ChannelIndex);
        var dialog=new VelocityDialog();
        dialog.Speed.Text=(slope*factor).ToString("G8",CultureInfo.InvariantCulture);
        dialog.Influence.Value=(decimal)Math.Clamp(100*dt/gap,1,99);
        if(await dialog.ShowDialog<bool>(Owner) && state==(vm.Version,vm.Selection,vm.ChannelIndex))
            Change(()=>vm.SetSpeed(i,side,t+gap*(double)(dialog.Influence.Value??33)/100,
                double.Parse(dialog.Speed.Text!,CultureInfo.InvariantCulture)/factor));
    }
}

public sealed partial class VelocityDialog : Window
{
    public VelocityDialog()
    {
        InitializeComponent();
        Apply.Click+=(_,_)=>Close(true);
    }
}

public sealed partial class CurveView
{
    internal bool Overlay;
    static readonly IBrush[] inks=[Brushes.Coral,Brushes.DeepSkyBlue,Brushes.Gold,Brushes.Orchid,Brushes.LightGreen];
    void OverlayTrack(DrawingContext dc,JsonArray keys,double factor,IBrush ink)
    {
        Point At(int i,string? arm=null)
        {
            var key=keys[i]!;
            var h=arm==null ? null : key[arm];
            return Map(start+Editor.Seconds(key["time"]!)+Editor.Scalar(h?[0]),
                (Editor.Scalar(key["value"])+Editor.Scalar(h?[1]))*factor);
        }
        var path=new StreamGeometry();
        using(var g=path.Open())
        {
            g.BeginFigure(At(0),false);
            for(int i=1;i<keys.Count;i++)
            {
                var a=keys[i-1]!["mode"]?.ToString();
                var b=keys[i]!["mode"]?.ToString();
                var p=At(i);
                if (a=="hold") {g.LineTo(new Point(p.X,At(i-1).Y));g.LineTo(p);}
                else if(a=="bezier" && b=="bezier") g.CubicBezierTo(At(i-1,"outgoing"),At(i,"incoming"),p);
                else if(a=="bezier" || b=="bezier") g.QuadraticBezierTo(a=="bezier"?At(i-1,"outgoing"):At(i,"incoming"),p);
                else g.LineTo(p);
            }
            g.EndFigure(false);
        }
        dc.DrawGeometry(null,new Pen(ink,1.4),path);
        for(int i=0;i<keys.Count;i++) dc.DrawEllipse(ink,null,At(i),3,3);
    }
}
