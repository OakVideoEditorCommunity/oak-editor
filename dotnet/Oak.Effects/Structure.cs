using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Globalization;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    // Keep the full project as the undo/save unit. Only preview and inspector
    // use a standalone document rooted at the open composition.
    readonly List<(int Index, int Frame)> scope = [];
    JsonObject Resolve(JsonObject document)
    {
        var root = document["root"]!.AsObject();
        foreach (var entry in scope)
            root = root["layers"]![entry.Index]!["source"]!["comp"]!.AsObject();
        return root;
    }
    readonly Stack<(int Scene,int Frame,int Selection,(int Index,int Frame)[] Scope)> parents = new();
    bool followingLink;
    public bool CanReturn => Inside || parents.Count > 0;
    void Follow(int scene)
    {
        followingLink = true;
        try { SceneIndex = scene; }
        finally { followingLink = false; }
        Notify(nameof(SceneIndex));
    }
    public bool Inside => scope.Count != 0;
    public bool IsComp => Selected?["source"] is JsonObject s && s["comp"] != null;
    public string Breadcrumb => CanReturn ? string.Join(" / ", parents.Reverse().Select(p=>scenes[p.Scene].Name).Concat(Names())) : L.T("Composition");
    IEnumerable<string> Names()
    {
        yield return DocumentName;
        var node = doc["root"]!;
        foreach (var entry in scope)
        {
            var layer = node["layers"]![entry.Index]!;
            yield return layer["name"]?.ToString() ?? "#" + layer["id"];
            node = layer["source"]!["comp"]!;
        }
    }
    public void EnterComp()
    {
        if (!IsComp)
            return;
        if (Selected!["comp_ref"] is {} key)
        {
            int target = FindScene(key.ToString());
            if (target < 0) throw new InvalidDataException("Missing composition");
            parents.Push((SceneIndex,Frame,Selection,scope.ToArray()));
            try { Follow(target); }
            catch { parents.Pop(); throw; }
            return;
        }
        scope.Add((Index, Frame));
        frame = selection = 0;
        Reload();
    }
    public void ExitComp()
    {
        if (!Inside)
        {
            if (!parents.TryPop(out var parent)) return;
            Follow(parent.Scene);
            scope.AddRange(parent.Scope);
            selection = parent.Selection;
            frame = parent.Frame;
            Reload();
            return;
        }
        var last = scope[^1];
        scope.RemoveAt(scope.Count - 1);
        selection = Layers.Count - 1 - last.Index;
        frame = last.Frame;
        Reload();
    }
    public void Precompose(int count, string name)
    {
        if (count < 1 || count > Index + 1 || string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException(L.T("Check the name and layer count"));
        int first = Index - count + 1;
        if (Layers[first]!["matte"] != null || (Index + 1 < Layers.Count && Layers[Index + 1]!["matte"] != null))
            throw new InvalidOperationException(L.T("Include the matte and its layer together"));
        var group = Layers.Skip(first).Take(count).Select(l => l!["id"]!.GetValue<ulong>()).ToHashSet();
        foreach (var l in Layers)
            if (l!["parent"] is { } parent && group.Contains(l["id"]!.GetValue<ulong>()) != group.Contains(parent.GetValue<ulong>()))
                throw new InvalidOperationException(L.T("Include parents and children together"));
        var root = LayerFactory.Object(LayerFactory.Fields(("size", new[] { Width, Height }), ("duration", Root["duration"])));
        var children = new JsonArray();
        root["layers"] = children;
        var wrapper = LayerFactory.Object(LayerFactory.Fields(("id", NextId), ("name", name)));
        string key = NewSceneId();
        wrapper["comp_ref"] = key;
        wrapper["source"] = new JsonObject { ["comp"] = root };
        Edit(ls =>
        {
            for (int i = 0; i < count; i++)
            {
                var layer = ls[first];
                ls.RemoveAt(first);
                children.Add(layer);
            }
            ls.Insert(first, wrapper);
            var resource = new JsonObject { ["version"]=1, ["root"]=root.DeepClone() };
            using var check = Quercus.Composition.Load(System.Text.Encoding.UTF8.GetBytes(resource.ToJsonString()));
            using var parent = Quercus.Composition.Load(System.Text.Encoding.UTF8.GetBytes(ls.Root.ToJsonString()));
            sceneIds.Add(key);
            scenes.Add((name,resource,Fps));
        });
        Notify(nameof(SceneNames), nameof(MultipleScenes));
    }

    ulong[] candidates = [];
    public string[] Parents { get; private set; } = [];
    public int ParentChoice
    {
        get; set;
    }
    void StructureFields()
    {
        var excluded = new HashSet<ulong>();
        if (HasLayer)
            excluded.Add(Selected!["id"]!.GetValue<ulong>());
        // Never offer a descendant as a parent.
        bool changed;
        do
        {
            changed = false;
            foreach (var l in Layers)
                if (l!["parent"] is { } p && excluded.Contains(p.GetValue<ulong>()))
                    changed |= excluded.Add(l["id"]!.GetValue<ulong>());
        } while (changed);
        var options = Layers.Reverse().Where(l => !excluded.Contains(l!["id"]!.GetValue<ulong>())).ToArray();
        candidates = options.Select(l => l!["id"]!.GetValue<ulong>()).ToArray();
        Parents = [L.T("None"), .. options.Select(l => $"{l!["id"]} · {l["name"]}")];
        var choice = Selected?["parent"] is { } parent ? Array.IndexOf(candidates, parent.GetValue<ulong>()) + 1 : 0;
        Notify(nameof(Parents), nameof(CanReturn), nameof(Inside), nameof(IsComp), nameof(Breadcrumb));
        ParentChoice = choice;
        Notify(nameof(ParentChoice));
        int mask = Math.Clamp(maskIndex, 0, Math.Max(0, MaskNames.Length - 1));
        Notify(nameof(MaskNames), nameof(HasMask));
        MaskIndex = mask;
    }
    public void ApplyParent()
    {
        var choice = ParentChoice;
        if (choice < 0)
            return;
        Edit(ls =>
        {
            var l = ls[Index]!.AsObject();
            if (choice == 0)
                l.Remove("parent");
            else
                l["parent"] = candidates[choice - 1];
        });
    }
    int maskIndex;
    public string[] MaskNames => Enumerable.Range(1, Selected?["masks"]?.AsArray().Count ?? 0).Select(i => $"{L.T("Mask")} {i}").ToArray();
    public bool HasMask => Selected?["masks"]?.AsArray().Count > 0;
    public string Feather { get; set; } = "0";
    public double FeatherRadius => double.TryParse(Feather, CultureInfo.InvariantCulture, out var radius) ? radius : 0;
    public bool Inverted
    {
        get; set;
    }
    public int MaskIndex
    {
        get => HasMask ? maskIndex : -1;
        set
        {
            if (!HasMask || value < 0 || value >= MaskNames.Length)
                return;
            maskIndex = value;
            var mask = Selected!["masks"]![value]!;
            Feather = mask["feather"]?.ToString() ?? "0";
            Inverted = mask["invert"]?.GetValue<bool>() ?? false;
            Notify(nameof(MaskIndex), nameof(Feather), nameof(FeatherRadius), nameof(Inverted));
            TimelineChanged?.Invoke();
        }
    }
    public void MaskAction(string command)
    {
        Edit(ls =>
        {
            var masks = ls[Index]!["masks"]!.AsArray();
            var mask = masks[maskIndex]!;
            if (command == "remove")
            {
                masks.RemoveAt(maskIndex);
                return;
            }
            if (command == "closePath")
            {
                bool closed = !(mask["closed"]?.GetValue<bool>() ?? true);
                mask["closed"] = closed;
                mask["stroke"] = closed ? 0 : 8;
                return;
            }
            if (command == "apply")
            {
                var feather = double.Parse(Feather, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (!double.IsFinite(feather) || feather is < 0 or > 128)
                    throw new FormatException(L.T("Feather · px"));
                mask["feather"] = feather;
                mask["invert"] = Inverted;
                return;
            }
            var keys = mask["keys"]!.AsArray();
            int i = keys.TakeWhile(k => Seconds(k!["time"]!) < LocalTime - 1e-6).Count();
            if (i < keys.Count && Math.Abs(Seconds(keys[i]!["time"]!) - LocalTime) < 1e-6)
            {
                if (keys.Count == 1)
                    throw new InvalidOperationException(L.T("Keep at least one path key"));
                keys.RemoveAt(i);
            }
            else
            {
                var points = PathCanvas.PointsAt(keys, LocalTime);
                keys.Insert(i, new JsonObject { ["time"] = Stamp(LocalTime), ["vertices"] = points });
            }
        });
    }
}

public sealed partial class EffectsView
{
    void FeatherChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider { IsLoaded: true } slider && (slider.IsPointerOver || slider.IsKeyboardFocusWithin))
            MaskFeather.Text = e.NewValue.ToString("0.##",CultureInfo.InvariantCulture);
    }

    void FeatherKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key != Avalonia.Input.Key.Enter) return;
        e.Handled = true;
        Change(() => vm.MaskAction("apply"));
    }

    void Structure(object? sender, RoutedEventArgs e) => Change(() =>
    {
        switch (((Control)sender!).Tag?.ToString())
        {
            case "parent":
                vm.ApplyParent();
                break;
            case "enter":
                vm.EnterComp();
                break;
            case "back":
                vm.ExitComp();
                break;
            case "group":
                vm.Precompose((int)(GroupCount.Value ?? 1), GroupName.Text ?? "");
                GroupMenu.Flyout?.Hide();
                break;
            case "rect":
            case "oval":
            case "polygon":
                var tool = ((Control)sender!).Tag?.ToString();
                vm.AddMask(tool == "oval", tool == "polygon" ? (int)(MaskSides.Value ?? 5) : 0);
                Paths.Motion = false;
                vm.Playing = false;
                vm.MaskIndex = vm.MaskNames.Length - 1;
                PathToggle.IsChecked = Paths.IsVisible = true;
                Paths.Refresh();
                break;
            case string action:
                vm.MaskAction(action);
                break;
        }
    });
}
