using Avalonia.Controls;
using Avalonia.Input;
using Oak.Application;

namespace OakEffects;

public sealed partial class EffectsView
{
    static readonly KeyModifiers Cmd = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    const KeyModifiers Alt = KeyModifiers.Alt, Shift = KeyModifiers.Shift;
    // Menu hints and the focused workspace share a single gesture table.
    internal static readonly Dictionary<string,KeyGesture> Gestures = new()
    {
        ["New composition"]=new(Key.N,Cmd), ["Settings"]=new(Key.K,Cmd),
        ["Import"]=new(Key.O,Cmd), ["Media"]=new(Key.I,Cmd),
        ["Text"]=new(Key.T,Cmd|Alt|Shift), ["solid"]=new(Key.Y,Cmd),
        ["adjustment"]=new(Key.Y,Cmd|Alt), ["null"]=new(Key.Y,Cmd|Shift|Alt),
        ["Precompose"]=new(Key.C,Cmd|Shift), ["Properties"]=new(Key.Y,Cmd|Shift),
        ["Visible"]=new(Key.V,Cmd|Alt|Shift), ["Duplicate"]=new(Key.D,Cmd),
        ["Up"]=new(Key.OemCloseBrackets,Cmd), ["Down"]=new(Key.OemOpenBrackets,Cmd),
        ["Handles"]=new(Key.H,Cmd|Shift), ["Curves"]=new(Key.F3,Shift),
        ["Mask"]=new(Key.N,Cmd|Shift), ["Graph"]=new(Key.F4,Shift),
        ["Key"]=new(Key.K,Alt|Shift)
    };

    bool WorkspaceShortcut(KeyEventArgs e)
    {
        foreach (var (command,gesture) in Gestures)
            if (gesture.Key==e.Key && gesture.KeyModifiers==e.KeyModifiers)
            {
                RunCommand(command);
                return true;
            }
        var m=e.KeyModifiers;
        if (vm.HasLayer && (e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets))
        {
            bool end=e.Key==Key.OemCloseBrackets;
            if (m==(Cmd|Shift))
            {
                Change(()=>vm.MoveLayer((end ? vm.Rows.Count-1 : 0)-vm.Index));
                return true;
            }
            if (m is not (KeyModifiers.None or Alt)) return false;
            vm.Playing=false;
            var row=vm.Rows[vm.Selection];
            // The displayed out frame is inclusive, the stored end is exclusive.
            double delta=(vm.Frame+(end ? 1 : 0))/vm.Fps-(end ? row.End : row.Start);
            Change(()=>vm.Retime(m==Alt ? (end ? "Out" : "In") : "Move",delta,0));
            return true;
        }
        if (vm.HasLayer && m==Cmd && (e.Key is Key.Up or Key.Down))
        {
            vm.Selection=Math.Clamp(vm.Selection+(e.Key==Key.Up ? -1 : 1),0,vm.Rows.Count-1);
            Tracks.Reveal(vm);
            return true;
        }
        if ((m==KeyModifiers.None || m==Shift && e.Key==Key.OemPlus) &&
            e.Key is Key.OemPlus or Key.OemMinus or Key.Add or Key.Subtract)
        {
            var viewport=Tracks.Viewport;
            viewport.Scroll(new TimelineWheel(0,0,e.Key is Key.OemPlus or Key.Add ? 2 : -2),
                viewport.At(vm.Frame/vm.Fps/vm.Duration)*Tracks.VisibleWidth,Tracks.VisibleWidth);
            Tracks.InvalidateVisual();
            Curves.InvalidateVisual();
            return true;
        }
        if (m==KeyModifiers.None && e.Key==Key.NumPad0)
        {
            RunCommand("Play");
            return true;
        }
        return false;
    }
}
