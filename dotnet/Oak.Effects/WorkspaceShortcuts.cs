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
        ["Text"]=new(Key.T,Cmd|Alt|Shift),
        ["adjustment"]=new(Key.Y,Cmd|Alt), ["null"]=new(Key.Y,Cmd|Shift|Alt),
        ["Precompose"]=new(Key.C,Cmd|Shift), ["Properties"]=new(Key.Y,Cmd|Shift),
        ["Visible"]=new(Key.V,Cmd|Alt|Shift), ["Duplicate"]=new(Key.D,Cmd),
        ["Up"]=new(Key.OemCloseBrackets,Cmd), ["Down"]=new(Key.OemOpenBrackets,Cmd),
        ["Handles"]=new(Key.H,Cmd|Shift), ["Curves"]=new(Key.F3,Shift),
        ["Mask"]=new(Key.N,Cmd|Shift), ["Graph"]=new(Key.F4,Shift),
        ["Key"]=new(Key.K,Alt|Shift)
    };

    internal int ShortcutPreset;
    readonly Dictionary<string,KeyGesture> custom=new(Gestures) { ["solid"]=new(Key.F6,Shift) };
    internal KeyGesture? BindingFor(string command) => ShortcutPreset==2 ? custom.GetValueOrDefault(command)
        : command=="solid" && ShortcutPreset==1 ? new(Key.Y,Cmd) : Gestures.GetValueOrDefault(command);
    static string PresetPath => Path.Combine(OakPaths.Current.Config,"effects-keys.txt");

    internal static (int Preset, Dictionary<string,KeyGesture> Keys) ReadBindings()
    {
        int preset = 0;
        var bindings = new Dictionary<string,KeyGesture>(Gestures) { ["solid"]=new(Key.F6,Shift) };
        if (!App.Smoke && File.Exists(PresetPath))
            try
            {
                var data=File.ReadAllLines(PresetPath);
                if (data.Length>0 && int.TryParse(data[0],out int index) && index is >=0 and <=2)
                {
                    var loaded=new Dictionary<string,KeyGesture>(bindings);
                    foreach (var line in data.Skip(1))
                    {
                        var pair=line.Split('=',2);
                        if (pair.Length==2 && bindings.ContainsKey(pair[0])) loaded[pair[0]]=KeyGesture.Parse(pair[1]);
                    }
                    if (loaded.Values.Distinct().Count()==loaded.Count)
                        foreach (var pair in loaded) bindings[pair.Key]=pair.Value;
                    preset=index;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        return (preset, bindings);
    }

    private bool applyingBindings;
    internal void ApplyBindings(Dictionary<string,KeyGesture> bindings)
    {
        foreach (var pair in bindings) custom[pair.Key] = pair.Value;
        applyingBindings = true;
        try
        {
            ShortcutPreset = 2;
            PresetBox.SelectedIndex = 2;
            BindCommand.Content = custom.Values.Reverse().ElementAt(Math.Max(0, CommandBox.SelectedIndex)).ToString();
        }
        finally { applyingBindings = false; }
    }

    internal static bool ReservedBinding(KeyGesture e) =>
                e.Key is Key.Delete or Key.Back || e.KeyModifiers==KeyModifiers.None ||
                e.KeyModifiers==Cmd && e.Key is Key.Z or Key.C or Key.V or Key.S or Key.A or Key.Y ||
                e.KeyModifiers==(Cmd|Shift) && e.Key is Key.Z or Key.S;

    void SetupPresets()
    {
        PresetBox.ItemsSource=new[]{"Oak","After Effects",L.T("Custom binding")};
        var commands=custom.Keys.Reverse().ToArray();
        CommandBox.ItemsSource=commands.Select(id=>L.T(id switch
        {
            "solid"=>"Solid layer shortcut","adjustment"=>"Adjustment layer","null"=>"Null object",
            "Graph"=>"Node graph",_=>id
        })).ToArray();
        CommandBox.SelectedIndex=0;
        var saved = ReadBindings();
        ShortcutPreset = saved.Preset;
        foreach (var pair in saved.Keys) custom[pair.Key] = pair.Value;
        string Command()=>commands[Math.Max(0,CommandBox.SelectedIndex)];
        void Update()
        {
            BindCommand.IsVisible=CommandBox.IsVisible=ShortcutPreset==2;
            BindCommand.Content=custom[Command()].ToString();
        }
        void Save()
        {
            Update();
            if (!App.Smoke && !applyingBindings) Change(()=>
            {
                Directory.CreateDirectory(OakPaths.Current.Config);
                File.WriteAllLines(PresetPath,custom.Select(pair=>pair.Key+"="+pair.Value).Prepend(ShortcutPreset.ToString()));
            });
        }
        PresetBox.SelectedIndex=ShortcutPreset;
        Update();
        PresetBox.SelectionChanged+=(_,_)=>{ ShortcutPreset=PresetBox.SelectedIndex; Save(); };
        CommandBox.SelectionChanged+=(_,_)=>Update();
        BindCommand.AddHandler(KeyDownEvent,(_,e)=>
        {
            if (e.Key is Key.Tab or Key.Escape) return;
            e.Handled=true;
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
            var gesture=new KeyGesture(e.Key,e.KeyModifiers);
            if (custom.Any(pair=>pair.Key!=Command() && pair.Value.Equals(gesture)) ||
                ReservedBinding(gesture))
            {
                BindCommand.Content=vm.Status=L.T("Shortcut unavailable");
                return;
            }
            custom[Command()]=gesture;
            Save();
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    bool WorkspaceShortcut(KeyEventArgs e)
    {
        foreach (var command in custom.Keys)
            if (BindingFor(command) is {} binding && binding.Key==e.Key && binding.KeyModifiers==e.KeyModifiers)
            {
                RunCommand(command);
                return true;
            }
        if (e.Key==Key.Y && e.KeyModifiers==Cmd)
        {
            HostHistory(true);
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
