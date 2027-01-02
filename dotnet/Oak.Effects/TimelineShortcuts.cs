using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    // Insert the native sample, not the rounded text shown in the inspector.
    internal void KeyAtCursor(bool toggle, params int[] indices)
    {
        if (!HasLayer) return;
        var channels=indices.Select(i=>Channels.ElementAt(i)).ToArray();
        if (channels.Any(c=>!c.Editable)) throw new InvalidOperationException(L.T("Controlled by an expression"));
        var remove=toggle && channels.All(c=>AtKey(c.Spec.Id)!=null);
        var missing=channels.Where(c=>AtKey(c.Spec.Id)==null).ToArray();
        if (remove || missing.Length>0)
        {
            Edit(ls=>{
                foreach (var c in remove ? channels : missing)
                {
                    var id=c.Spec.Id;
                    var keys=Curve(ls[Index]!,id);
                    if (remove)
                    {
                        keys.RemoveAt(Track(id)!.IndexOf(AtKey(id)));
                        FinishRemoval(ls[Index]!,id);
                    }
                    else
                    {
                        string mode="linear";
                        var prev=keys.LastOrDefault(k=>Seconds(k!["time"]!)<LocalTime);
                        if (prev?["mode"]?.ToString()=="hold") mode="hold";
                        Put(keys,new JsonObject { ["time"]=Stamp(LocalTime), ["value"]=c.Initial/c.Spec.Factor,
                            ["mode"]=mode },false);
                    }
                }
            });
        }
        Marked.Clear();
        if (!remove)
            foreach (var c in channels)
                if (AtKey(c.Spec.Id) is {} key) Marked.Add((Selection,c.Spec.Id,Seconds(key["time"]!)));
        TimelineChanged?.Invoke();
    }

    internal void JumpVisible(int direction)
    {
        if (!HasLayer) return;
        Playing=false;
        var frames=VisibleSpecs.SelectMany(s=>Track(s.Id)?.Select(k=>
            (int)Math.Round((Seconds(k!["time"]!)+Rows[Selection].Start)*Fps)) ?? Enumerable.Empty<int>());
        Frame=direction<0 ? frames.Where(f=>f<Frame).DefaultIfEmpty(Frame).Max() :
            frames.Where(f=>f>Frame).DefaultIfEmpty(Frame).Min();
    }
}

public sealed partial class EffectsView
{
    (Key Key,long Time,ulong Layer) lastFilter;
    bool TimelineShortcut(KeyEventArgs e)
    {
        var modifiers=e.KeyModifiers;
        bool shift=modifiers==KeyModifiers.Shift;
        bool plain=modifiers==KeyModifiers.None;
        int[] group=e.Key switch
        {
            Key.A=>[6,7], Key.P=>[0,1], Key.S=>[2,3], Key.R=>[4], Key.T=>[5], _=>[]
        };
        bool keyGroup=modifiers==(KeyModifiers.Alt|KeyModifiers.Shift) ||
            (OperatingSystem.IsMacOS() && modifiers==KeyModifiers.Alt);
        if (vm.HasLayer && group.Length>0 && (plain || shift || keyGroup))
        {
            vm.Playing=false;
            vm.AnimatedOnly=false;
            vm.ChannelIndex=group[0];
            if (!keyGroup) Tracks.Filter(vm,group.Select(i=>Editor.Specs[i].Id),shift);
            if (keyGroup) Change(()=>vm.KeyAtCursor(true,group));
            Tracks.Reveal(vm);
            return true;
        }
        var command=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control;
        bool commandArrow=(modifiers==command || modifiers==(command|KeyModifiers.Shift)) &&
            e.Key is Key.Left or Key.Right;
        if (commandArrow || (plain || shift) && e.Key is Key.PageUp or Key.PageDown or Key.Left or Key.Right)
        {
            int direction=e.Key is Key.PageUp or Key.Left ? -1 : 1;
            Seek(vm.Frame+direction*(modifiers.HasFlag(KeyModifiers.Shift)?10:1));
            return true;
        }
        if (!plain) return false;
        var now=Environment.TickCount64;
        var layer=vm.Selected==null ? 0 : Editor.NodeId(vm.Selected);
        bool twice=lastFilter.Key==e.Key && now-lastFilter.Time<500 && layer==lastFilter.Layer;
        lastFilter=twice ? default : (e.Key,now,layer);
        switch (e.Key)
        {
            case Key.Home: Seek(0); break;
            case Key.End: Seek(vm.Count-1); break;
            case Key.J: case Key.K: vm.JumpVisible(e.Key==Key.J?-1:1); break;
            case Key.I when vm.HasLayer: Seek((int)Math.Round(vm.Rows[vm.Selection].Start*vm.Fps)); break;
            case Key.O when vm.HasLayer: Seek((int)Math.Ceiling(vm.Rows[vm.Selection].End*vm.Fps)-1); break;
            case Key.U when vm.HasLayer:
                vm.AnimatedOnly=false;
                Tracks.Filter(vm,[twice?"@modified":"@animated"]);
                Tracks.Reveal(vm);
                break;
            case Key.M when vm.HasLayer:
                RevealInspector?.Invoke();
                vm.AnimatedOnly=false;
                vm.Playing=false;
                Paths.Motion=false;
                Tracks.Filter(vm,twice ? ["@mask","@details"] : ["@mask"]);
                PathToggle.IsChecked=Paths.IsVisible=true;
                Paths.Refresh();
                Dispatcher.UIThread.Post(() => (twice && vm.HasMask ? (Control)MaskFeather : RectMask).BringIntoView());
                break;
            case Key.E when vm.HasLayer:
                vm.AnimatedOnly=false;
                Tracks.Filter(vm,["exposure","saturation","blur","@effects"]);
                RevealInspector?.Invoke();
                Dispatcher.UIThread.Post(()=>EffectChoice.BringIntoView());
                break;
            default: return false;
        }
        return true;
    }
}
