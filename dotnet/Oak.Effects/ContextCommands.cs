using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace OakEffects;

public sealed partial class EffectsView
{
    internal Action? RevealInspector;

    internal LibraryEffect[] Catalog()
    {
        string Category(string effect) => effect switch
        {
            "Tint" or "Vignette" or "Posterize" or "Gamma" or "Saturation" or "Invert" or "WhiteBalance" or "Grade" or "Clamp" or
                "ThreeWayColor" or "ColorMatrix" or "ColorCorrect" => "Color correction",
            "Blur" or "Sharpen" or "DirBlur" => "Blur and sharpen",
            "ChromaKey" or "Despill" or "ColorDifferenceKey" or "Dilate" or "Erode" => "Keying and matte",
            "Perspective" or "Transform" or "Mirror" or "Flip" or "Swirl" or "Wave" or "Ripple" or "Tile" or "Crop" or "CornerPin" => "Distort and transform",
            "Opacity" or "Merge" or "KeyMix" => "Blending and compositing",
            _ => "Generate and stylize"
        };
        return vm.Effects.Select(name =>
        {
            if (vm.Plugins.TryGetValue(name,out var plugin))
            {
                string group = string.IsNullOrWhiteSpace(plugin.OpenFxGroup) ? "OpenFX" : "OpenFX / " + plugin.OpenFxGroup;
                return new LibraryEffect(name,plugin.Name,group,true);
            }
            return new LibraryEffect(name,L.T(name),L.T(Category(name)),false);
        }).ToArray();
    }

    internal void ApplyLibraryEffect(string name)
    {
        if (!vm.HasLayer) { vm.Status=L.T("Add a layer to begin"); return; }
        EffectChoice.SelectedIndex = vm.EffectIndex = Array.IndexOf(vm.Effects,name);
        AddEffect(this,new RoutedEventArgs());
        RevealInspector?.Invoke();
        Dispatcher.UIThread.Post(() => EffectChoice.BringIntoView());
    }

    internal void PopulateEffects(MenuItem menu)
    {
        menu.Items.Clear();
        var categories = new Dictionary<string,MenuItem>();
        foreach (var effect in Catalog())
        {
            var parent = menu;
            string path = "";
            foreach (string component in effect.Group.Split('/',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                path += "/" + component;
                if (!categories.TryGetValue(path,out var category))
                {
                    category = new MenuItem { Header=component };
                    categories.Add(path,category);
                    parent.Items.Add(category);
                }
                parent = category;
            }
            var option = new MenuItem { Header=effect.Label,Tag=effect.Id };
            option.Click += (_,_) => ApplyLibraryEffect(effect.Id);
            parent.Items.Add(option);
        }
    }

    void WireLayerSelection()
    {
        foreach (var context in new[] { LayerList.ContextMenu!, Tracks.ContextMenu! })
        {
            var effects = context.Items.OfType<MenuItem>().Single(item => Equals(item.Tag,"Effects"));
            PopulateEffects(effects);
            context.Opening += (_,_) =>
            {
                foreach (var item in context.Items.OfType<MenuItem>())
                    item.IsEnabled = vm.HasLayer || item.Tag is "Text" or "Vector" or "Media";
            };
        }
        LayerList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is not Visual v || (v as ListBoxItem ?? v.FindAncestorOfType<ListBoxItem>())?.DataContext is not LayerRow row) return;
            if (v.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
            PickLayer(row,e.KeyModifiers,e.GetCurrentPoint(LayerList).Properties.IsRightButtonPressed);
            e.Handled=true;
            vm.Marked.Clear();
            Tracks.InvalidateVisual();
            LayerList.Focus();
        }, RoutingStrategies.Tunnel, true);
    }

    void DeleteLayer()
    {
        if (!vm.HasLayer) return;
        Change(() => vm.RemoveNodes(vm.SelectedNodes.ToArray()));
    }

    void ContextAction(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string command }) RunCommand(command);
    }

    internal void RunCommand(string command)
    {
        var args = new RoutedEventArgs();
        switch (command)
        {
            case "New composition": case "Import": case "Settings":
                ProjectAction(new MenuItem { Tag=command },args); return;
            case "solid": case "adjustment": case "null":
                LayerAction(new MenuItem { Tag=command },args); return;
            case "Handles":
                HandleToggle.IsChecked=HandleToggle.IsChecked!=true;
                UpdateHandles(); return;
            case "Curves": vm.Graph=!vm.Graph; return;
            case "Graph": ToggleGraph?.Invoke(); return;
            case "Text": AddText(this,args); return;
            case "Vector": AddVector(this,args); return;
            case "Media": AddMedia(this,args); return;
            case "Audio": AddAudio(this,args); return;
            case "Link": if (!vm.Inside) LinkTimeline(); return;
            case "Export": Export(this,args); return;
            case "Play": Play(this,args); return;
        }
        if (!vm.HasLayer) return;
        switch (command)
        {
            case "Up": case "Down": case "Duplicate":
                LayerAction(new MenuItem { Tag=command },args); break;
            case "Precompose": GroupMenu.Flyout?.ShowAt(GroupMenu); break;
            case "Mask": Structure(new MenuItem { Tag="rect" },args); break;
            case "Delete": DeleteLayer(); break;
            case "Properties": Properties(this,args); break;
            case "BatchValue": Change(vm.ApplyToSelection); break;
            case "Lock":
                bool locked=!vm.Rows[vm.Selection].Locked;
                Change(()=>vm.Annotate(vm.SelectedNodes.ToArray(),n=>n with {Locked=locked}));
                break;
            case "Note": EditNodeNote?.Invoke(Editor.NodeId(vm.Selected!)); break;
            case "Solo":
                ulong id=Editor.NodeId(vm.Selected!);
                PreviewGraph(Solo==id ? 0 : id);
                break;
            case "Visible": Change(()=>vm.Edit(ls=>
            {
                bool show=!(vm.Selected!["enabled"]?.GetValue<bool>() ?? true);
                foreach (var node in vm.SelectedNodes) Editor.Node(ls,node)["enabled"]=show;
            })); break;
            case "CenterX": Handles.Center(true); break;
            case "CenterY": Handles.Center(false); break;
            case "Linear": case "Hold": case "Bezier":
                Change(()=>vm.KeyMode(command=="Linear"?0:command=="Hold"?1:2)); break;
            case "Incoming": case "Outgoing": EditVelocity(command=="Incoming"); break;
            case "Value": Dispatcher.UIThread.Post(()=>Tracks.EditKeyValue?.Invoke()); break;
            case "Key": Keyframe(this,args); break;
            case "Previous": vm.JumpKey(-1); break;
            case "Next": vm.JumpKey(1); break;
            case "copy": case "paste": case "ease": case "all": case "remove":
                MotionAction(new MenuItem { Tag=command },args); break;
        }
    }
}
