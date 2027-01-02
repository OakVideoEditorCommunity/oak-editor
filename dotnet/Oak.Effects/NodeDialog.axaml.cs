using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class NodeDialog : Window
{
    readonly Editor vm = null!;
    JsonNode tree = JsonValue.Create("value")!;
    JsonArray stack = [];
    bool expressions = true, changed, stackChanged;
    string synced = "";
    readonly ChannelSpec[] channels = Editor.Specs.Where(c => c.Id != "source_time").ToArray();
    public NodeDialog()
    {
        InitializeComponent();
    }
    internal NodeDialog(Editor editor) : this()
    {
        vm = editor;
        Target.Text = $"{vm.LayerName}   /   {vm.SelectedChannel.Name}   ·   {vm.Timecode}";
        stack = vm.Selected!["effects"]?.DeepClone().AsArray() ?? [];
        tree = vm.Expression?.DeepClone() ?? tree;
        Input.Text = synced = vm.Expression == null ? "" : Formula.Print(tree);
        Presets.ItemsSource = new[] { "Oscillate", "Spin", "Loop keys", "Pulse", "wiggle()", "loopOut()", "pingpong", "valueAtTime()", "wiggle + sin", "seedRandom()" }.Select(L.T).ToArray();
        Layers.ItemsSource = vm.PropertySources;
        Channels.ItemsSource = channels.Select(c => L.T(c.Name)).ToArray();
        Effects.ItemsSource = vm.EffectNames;
        Presets.SelectedIndex = Channels.SelectedIndex = Effects.SelectedIndex = 0;
        Layers.SelectedIndex = vm.Selection;
        Board.EditorEffectName = id => L.T(vm.Effects.FirstOrDefault(n => n.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? id);
        Board.Picked += () =>
        {
            Parameters.IsVisible = false;
            if (expressions && Board.Selected?.Data is { } n)
                Fragment.Text = Formula.Print(n);
            if (!expressions && Board.Selected?.Data?["params"] is JsonObject map && map.Count > 0)
            {
                Parameter.ItemsSource = map.Select(p => p.Key).ToArray();
                Parameter.SelectedIndex = 0;
                ShowInput();
                Parameters.IsVisible = true;
            }
        };
        Board.Connect += (source, dest) => Try(() =>
        {
            if (expressions)
                ReplaceNode(dest.Data!, source.Data!);
            else
                Move(stack.IndexOf(source.Data), stack.IndexOf(dest.Data));
        });
        Input.TextChanged += (_, _) => { if (Input.Text != synced) Sample.Text = ""; };
        EnableCompletion();
        Try(() => Refresh());
    }
    void Try(Action fn)
    {
        Problem.Text = "";
        try
        {
            fn();
        }
        catch (Exception ex) { Problem.Text = ex.Message; }
    }
    void Refresh(string? sample = null)
    {
        FormulaTools.IsVisible = Subtree.IsVisible = expressions;
        EffectTools.IsVisible = !expressions;
        FormulaTab.Classes.Set("primary", expressions);
        EffectsTab.Classes.Set("primary", !expressions);
        Help.Text = L.T(expressions ? "Drag an output to an input to copy a branch. Edit a selected branch below. Units are raw ratios and seconds." : "Drag effects horizontally to reorder. Select a card to bypass or remove it.");
        Board.Build(expressions ? tree : stack, expressions ? vm.SelectedChannel.Name : vm.LayerName, !expressions);
        if (expressions)
            Sample.Text = "= " + (sample ?? vm.EvaluateDraft(tree));
    }
    void Switch(object? sender, RoutedEventArgs e) => Try(() =>
    {
        if (expressions)
            Sync();
        expressions = sender == FormulaTab;
        Viewport.Offset = default;
        Refresh();
    });
    void Sync()
    {
        var text = Input.Text ?? "";
        if (text == synced)
            return;
        Update(string.IsNullOrWhiteSpace(text) ? null : new Formula(text, vm).Parse());
    }
    void Update(JsonNode? node)
    {
        if (node != null && Formula.Print(node).Length > 4096)
            throw new InvalidOperationException(L.T("Formula too large"));
        var sample = node == null ? null : vm.EvaluateDraft(node);
        tree = node ?? JsonValue.Create("value")!;
        changed = true;
        Input.Text = synced = node == null ? "" : Formula.Print(tree);
        Refresh(sample);
    }
    void Build(object? s, RoutedEventArgs e) => Try(() => { if (Input.Text == synced) Refresh(); else Sync(); });
    void Clear(object? s, RoutedEventArgs e) => Try(() => Update(null));
    void Preset(object? s, RoutedEventArgs e) => Try(() => Update(new Formula(Presets.SelectedIndex switch
    {
        0 => "value + 40 * sin(time * 4)",
        1 => "value + time * 90",
        2 => "loop(2)",
        4 => "wiggle(5, 10)",
        5 => "loopOut()",
        6 => "loopOut(\"pingpong\")",
        7 => "valueAtTime(time - 0.5)",
        8 => "wiggle(2, 5) + Math.sin(time * Math.PI * 2) * 10",
        9 => "seedRandom(8, true); value + random(-5, 5)",
        _ => "value * (0.8 + 0.2 * cos(time * 5))"
    }).Parse()));
    void Reference(object? s, RoutedEventArgs e) => Try(() =>
    {
        var id = vm.PropertySources[Layers.SelectedIndex].Split(' ')[0];
        var reference = $"property({id}, {channels[Channels.SelectedIndex].Id})";
        ReplaceNode(Board.Selected!.Data!, new Formula(reference).Parse());
    });
    void ShowInput()
    {
        if (Board.Selected?.Data?["params"] is JsonObject map && Parameter.SelectedItem is string key)
            Number.Text = map[key]?.ToString();
    }
    void PickInput(object? sender, SelectionChangedEventArgs e) => ShowInput();
    void SetNumber(object? sender, RoutedEventArgs e) => Try(() =>
    {
        if (Board.Selected?.Data?["params"] is not JsonObject map || Parameter.SelectedItem is not string key)
            return;
        if (!double.TryParse(Number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new FormatException(L.T("A finite value is required"));
        map[key] = value;
        stackChanged = true;
        ShowInput();
    });
    void Wrap(object? sender, RoutedEventArgs e) => Try(() =>
    {
        var n = Board.Selected!.Data!;
        var op = ((Button)sender!).Tag!.ToString()!;
        JsonNode next = op switch
        {
            "time" or "value" => JsonValue.Create(op)!,
            "sin" or "cos" => new JsonObject { [op] = n.DeepClone() },
            _ => new JsonObject { [op] = new JsonArray(n.DeepClone(), new JsonObject { ["constant"] = 1 }) }
        };
        ReplaceNode(n, next);
    });
    void ReplaceNode(JsonNode dest, JsonNode source)
    {
        if (Input.Text != synced)
            throw new InvalidOperationException(L.T("Build the formula before editing nodes"));
        for (var p = dest.Parent; p != null; p = p.Parent)
            if (p == source)
                throw new InvalidOperationException(L.T("Cyclic connection"));
        if (dest == source)
            return;
        // Clone before modifying the draft so a rejected connection is atomic.
        var clone = tree.DeepClone();
        JsonNode Corresponding(JsonNode n)
        {
            if (n.Parent == null)
                return clone;
            var parent = Corresponding(n.Parent);
            return n.Parent is JsonArray a ? parent[a.IndexOf(n)]! : parent[n.Parent.AsObject().First(k => k.Value == n).Key]!;
        }
        if (dest == tree)
            clone = source.DeepClone();
        else
            { var target = Corresponding(dest); if (target.Parent is JsonArray a) a[a.IndexOf(target)] = source.DeepClone(); else target.Parent![target.Parent.AsObject().First(k=>k.Value==target).Key] = source.DeepClone(); }
        if (clone.ToJsonString().Length > 65536 || Formula.Print(clone).Length > 4096)
            throw new InvalidOperationException(L.T("Formula too large"));
        Update(clone);
    }
    void Replace(object? s, RoutedEventArgs e) => Try(() => ReplaceNode(Board.Selected!.Data!, new Formula(Fragment.Text ?? "", vm).Parse()));
    void Move(int from, int to)
    {
        if (to < 0 || to >= stack.Count || from < 0)
            return;
        var effect = stack[from];
        stack.RemoveAt(from);
        stack.Insert(to, effect);
        ShowEffect(to);
    }
    void ShowEffect(int i)
    {
        stackChanged = true;
        Refresh();
        Board.SelectEffect(i);
        Viewport.Offset = new Vector(Math.Max(0, i * 196 - 280), 0);
    }
    void EditEffect(object? s, RoutedEventArgs e) => Try(() =>
    {
        int i = Board.Selected?.Data is { } data ? stack.IndexOf(data) : -1;
        string action = ((Button)s!).Tag!.ToString()!;
        if (action == "add")
        {
            stack.Add((JsonNode)EffectsView.NewEffect(vm.Effects[Effects.SelectedIndex], vm));
            ShowEffect(stack.Count - 1);
            return;
        }
        if (i < 0)
            return;
        if (action is "left" or "right")
        {
            Move(i, i + (action == "left" ? -1 : 1));
            return;
        }
        if (action == "remove")
            stack.RemoveAt(i);
        else
            stack[i]!["enabled"] = !(stack[i]!["enabled"]?.GetValue<bool>() ?? true);
        ShowEffect(Math.Min(i, stack.Count - 1));
    });
    void Cancel(object? s, RoutedEventArgs e) => Close();
    void Apply(object? s, RoutedEventArgs e) => Try(() =>
    {
        Sync();
        if (changed || stackChanged)
            vm.CommitNodes(changed, synced == "" ? null : tree, stackChanged ? stack : null);
        Close();
    });
}
