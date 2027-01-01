using Avalonia.Controls;
using Oak.Application;
using Avalonia.Interactivity;
using System.Globalization;
using System.Text.Json.Nodes;

namespace OakEffects;

public sealed class PropertyRow(string label)
{
    public string Label => label;
    public string DisplayLabel => L.T(label);
    public string DisplayAction => L.T(ActionLabel);
    public string Value { get; set; } = "";
    public string[] Choices { get; init; } = [];
    public string[] DisplayChoices => Choices.Select(L.T).ToArray();
    public int ChoiceIndex
    {
        get => Array.IndexOf(Choices, Choice);
        set
        {
            if (value >= 0 && value < Choices.Length)
                Choice = Choices[value];
        }
    }
    public string? Choice
    {
        get; set;
    }
    public string ActionLabel { get; init; } = "Edit ›";
    public bool IsAction => Run != null;
    public bool IsChoice => Choices.Length > 0;
    public Control? Picker { get; internal set; }
    public bool IsColor => Picker != null;
    public bool IsText => !IsChoice && !IsAction && !IsColor;
    public bool Movable => Move != null;
    public bool Removable => Remove != null;
    internal Action? Run
    {
        get; init;
    }
    internal Action? Remove
    {
        get; set;
    }
    internal Action<int>? Move
    {
        get; set;
    }
    internal Action<string>? Write
    {
        get; init;
    }
    internal void Flush() => Write?.Invoke(IsChoice ? Choice ?? Value : Value);
}

// Every page edits the same isolated snapshot. Only Apply validates and
// swaps the layer, so arbitrary navigation and edits are one undo step.
public sealed partial class InspectorDialog : Window
{
    readonly Stack<(string Title, Action Draw)> pages = new();
    readonly List<PropertyRow> rows = [];
    readonly Editor vm = null!;
    readonly JsonObject layer = null!;
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static readonly string[] Properties = ["x", "y", "anchor_x", "anchor_y", "scale_x", "scale_y", "rotation", "opacity", "source_time", "exposure", "saturation", "blur"];
    public InspectorDialog() => InitializeComponent();
    readonly EffectsView? viewer;
    internal InspectorDialog(Editor editor, EffectsView? view = null) : this()
    {
        viewer = view;
        vm = editor;
        var copy = JsonNode.Parse(editor.Json)!["root"]!["layers"]!;
        layer = copy[editor.Index]!.AsObject();
        Push(editor.LayerName, () => Layer(layer));
    }
    void Push(string name, Action draw)
    {
        pages.Push((name, draw));
        Refresh();
    }
    void Refresh()
    {
        Problem.Text = "";
        Form.ItemsSource = null;
        rows.Clear();
        Heading.Text = string.Join("  /  ", pages.Reverse().Select(p => L.T(p.Title)));
        Return.IsEnabled = pages.Count > 1;
        Hint.Text = L.T("Changes stay in this dialog until you apply the layer.");
        pages.Peek().Draw();
        Form.ItemsSource = rows.ToArray();
        Scroller.ScrollToHome();
    }
    void Flush()
    {
        foreach (var row in rows)
            row.Flush();
    }
    void Safe(Action action)
    {
        try
        {
            Flush();
            action();
        }
        catch (Exception ex) { Problem.Text = ex.Message; }
    }
    static PropertyRow Row(object? sender) => (PropertyRow)((Button)sender!).Tag!;
    void Act(object? s, RoutedEventArgs e) => Safe(() => Row(s).Run!());
    void Delete(object? s, RoutedEventArgs e) => Safe(() => { Row(s).Remove!(); Refresh(); });
    void Up(object? s, RoutedEventArgs e) => Move(Row(s), -1);
    void Down(object? s, RoutedEventArgs e) => Move(Row(s), 1);
    void Move(PropertyRow row, int delta) => Safe(() => { row.Move!(delta); Refresh(); });
    void Back(object? s, RoutedEventArgs e) => Safe(() => { pages.Pop(); Refresh(); });
    void Apply(object? s, RoutedEventArgs e) => Safe(() => { Commit(); Close(); });
    void Cancel(object? s, RoutedEventArgs e) => Close();
    internal void Commit()
    {
        var result = layer.DeepClone();
        SortKeys(result);
        vm.Edit(ls => ls[vm.Index] = result);
    }
    static void SortKeys(JsonNode? node)
    {
        if (node is JsonObject obj)
            foreach (var pair in obj)
                SortKeys(pair.Value);
        if (node is not JsonArray a)
            return;
        foreach (var child in a)
            SortKeys(child);
        if (a.Count < 2)
            return;
        JsonNode?[]? sorted = null;
        if (a[0] is JsonObject key && key["time"] != null)
            sorted = a.OrderBy(k => Editor.Seconds(k!["time"]!)).ToArray();
        else if (a[0] is JsonArray { Count: 2 } pairValue && pairValue[1] is JsonArray)
            sorted = a.OrderBy(k => Parse(k![0]!.ToString())).ToArray();
        if (sorted == null)
            return;
        a.Clear();
        foreach (var child in sorted)
            a.Add(child);
    }

    PropertyRow Add(PropertyRow row)
    {
        rows.Add(row);
        return row;
    }
    PropertyRow ButtonRow(string label, string action, Action run) => Add(new(label) { ActionLabel = action, Run = run });
    PropertyRow Field(string label, string initial, Action<string> set, params string[] choices)
        => Add(new(label)
        {
            Value = initial,
            Choice = initial,
            Choices = choices,
            Write = v => { if (v != initial) set(v); }
        });
    void Text(JsonObject o, string key, string label, string fallback = "", params string[] options)
        => Field(label, o[key]?.ToString() ?? fallback, v => o[key] = v, options);
    static double Parse(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, Invariant, out var d) || !double.IsFinite(d))
            throw new FormatException($"Expected a finite number, got ‘{value}’");
        return d;
    }
    void Number(JsonObject o, string key, string label, double fallback = 0)
        => Field(label, o[key]?.ToString() ?? fallback.ToString(Invariant), v => o[key] = Parse(v));
    void Flag(JsonObject o, string key, string label, bool fallback = false)
        => Field(label, (o[key]?.GetValue<bool>() ?? fallback) ? "On" : "Off", v => o[key] = v == "On", "On", "Off");
    static string Join(JsonArray values) => string.Join(", ", values.Select(v => v?.ToString()));
    static JsonArray Numbers(string s) => new(s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => (JsonNode)Parse(v)).ToArray());
    void Tuple(JsonObject o, string key, string label, string fallback = "")
    {
        var values = o[key] as JsonArray;
        if (key is "solid" or "rgba" or "color" || (values != null && EffectsView.IsColorVector(key,values)))
        {
            ColorField(label, values ?? Numbers(fallback), v => o[key]=v, key is not ("solid" or "rgba" or "color"));
            return;
        }
        Field(label, values == null ? fallback : Join(values), v => o[key] = Numbers(v));
    }

    void ColorField(string label, JsonArray values, Action<JsonArray> set, bool normalized=false)
    {
        double Read(int i) => Parse(values[i]!.ToString())/(normalized ? 1 : 255);
        var initial = new RgbaColor(Read(0),Read(1),Read(2),values.Count == 4 ? Read(3) : 1);
        var picker = new ParameterColorPicker(initial) { EyedropperEnabled=viewer != null };
        Add(new(label) { Picker=picker });
        void Apply(RgbaColor color)
        {
            picker.Value = color;
            if (normalized)
            {
                var rgba = new JsonArray(color.R,color.G,color.B);
                if (values.Count == 4) rgba.Add((JsonNode)color.A);
                set(rgba);
            }
            else
            {
                var bytes = Convert.FromHexString(InspectorColorMath.FormatHex(color,true)[1..]);
                set(new JsonArray((int)bytes[0],(int)bytes[1],(int)bytes[2],(int)bytes[3]));
            }
        }
        picker.ColorCommitted += Apply;
        picker.EyedropperRequested += () =>
        {
            if (viewer == null || Owner is not Window owner) return;
            var version = vm.Version;
            int index = vm.Index;
            Hide();
            viewer.PickCompositionColor(color =>
            {
                if (!owner.IsVisible || vm.Version != version || vm.Index != index) { Close(); return; }
                if (color is {} c) Apply(normalized ? EyedropperColorMath.SdrSrgbToAcesCg(c.R,c.G,c.B,c.A) : c);
                _ = ShowDialog(owner);
            });
        };
    }
    void Time(JsonObject o, string key, string label, double fallback = 0)
    {
        string current = o[key] is { } t ? Editor.Seconds(t).ToString("G15", Invariant) : fallback.ToString(Invariant);
        Field(label, current, v => { var (n, d) = Editor.Time(Parse(v)); o[key] = new JsonArray(n, d); });
    }
    PropertyRow Page(string title, Action draw, string action = "Edit ›") => ButtonRow(title, action, () => Push(title, draw));
    void Section(JsonObject o, string key, string title, Func<JsonNode> create, Action<JsonNode> draw)
    {
        var row = ButtonRow(title, o[key] == null ? "+ Add" : "Edit ›", () =>
        {
            var child = o[key] ??= create();
            Push(title, () => draw(child));
        });
        if (o[key] != null)
            row.Remove = () => { o.Remove(key); if (key == "params") o.Remove("curves"); };
    }
    void List(JsonArray list, string title, Func<JsonNode> create, Action<JsonNode> draw, bool movable = true)
    {
        foreach (var node in list.ToArray())
        {
            var item = node!;
            string suffix = item is JsonObject o ? (o["time"] is { } time ? $" · {Editor.Seconds(time):0.###} s" :
                (o["name"] ?? o["type_id"])?.ToString()?.Split('.').Last() ?? "") : "";
            var row = Page($"{title} {list.IndexOf(item) + 1} {suffix}", () => draw(item));
            row.Remove = () => list.Remove(item);
            if (movable)
                row.Move = d =>
                {
                    int i = list.IndexOf(item);
                    if (i + d < 0 || i + d >= list.Count)
                        return;
                    list.RemoveAt(i);
                    list.Insert(i + d, item);
                };
        }
        ButtonRow(title, "+ Add", () => { var node = create(); list.Add(node); Push(title, () => draw(node)); });
    }
    void Layer(JsonObject o)
    {
        Text(o, "name", "Layer name");
        Flag(o, "enabled", "Visible", true);
        Time(o, "start", "Start · seconds");
        Time(o, "end", "End · seconds", vm.Duration);
        Time(o, "source_in", "Source in · seconds");
        Text(o, "blend", "Blend", "normal", "normal", "multiply", "screen", "add", "darken", "color_burn", "linear_burn", "darker_color", "lighten", "color_dodge", "linear_dodge", "lighter_color", "overlay", "soft_light", "hard_light", "linear_light", "vivid_light", "pin_light", "hard_mix", "difference", "exclusion", "subtract", "divide", "hue", "saturation", "color", "luminosity", "dissolve", "dancing_dissolve", "classic_color_burn", "classic_color_dodge", "classic_difference", "stencil_alpha", "stencil_luma", "silhouette_alpha", "silhouette_luma", "alpha_add", "luminescent_premul");
        if (o["source"]?.ToString() != "adjustment" && o["source"]?.ToString() != "null")
            Section(o, "shutter", "Motion blur", () => LayerFactory.Object(LayerFactory.Fields(("seconds", 0.5 / vm.Fps), ("samples", 8))), n =>
            {
                Number(n.AsObject(), "seconds", "Shutter · seconds");
                Number(n.AsObject(), "samples", "Samples · 2–32");
            });
        Field("Track matte", o["matte"]?.ToString() ?? "None", v => { if (v == "None") o.Remove("matte"); else o["matte"] = v; },
            "None", "alpha", "inverted_alpha", "luma", "inverted_luma");
        var siblings = o.Parent!.AsArray();
        var names = siblings.Where(l => l != o).Select(l => $"{l!["id"]} · {l["name"]}").ToArray();
        var current = names.FirstOrDefault(s => s.Split(' ')[0] == o["parent"]?.ToString()) ?? "None";
        Field("Transform parent", current, v => { if (v == "None") o.Remove("parent"); else o["parent"] = ulong.Parse(v.Split(' ')[0]); }, ["None", .. names]);
        if (o["source"] is JsonObject src)
        {
            var (kind, data) = src.First();
            Page("Source · " + kind, () => Source(kind, data!.AsObject()));
            if (kind is "audio" or "media" or "comp")
                Section(o, "audio", "Audio mix", () => LayerFactory.Object(LayerFactory.Fields(("gain_db", 0), ("pan", 0), ("mute", false))), mix =>
                {
                    var a = mix.AsObject();
                    Number(a, "gain_db", "Gain · dB");
                    Number(a, "pan", "Pan · −1 to 1");
                    Flag(a, "mute", "Mute");
                });
        }
        Page("Animation", () => Animation(o));
        Page("Expressions", () => Expressions(o));
        Section(o, "masks", "Masks", () => new JsonArray(), m => List(m.AsArray(), "Mask", NewContour, c => Contour(c.AsObject(), true)));
        Section(o, "effects", "Effects", () => new JsonArray(), f => List(f.AsArray(), "Effect", () => LayerFactory.Object(LayerFactory.Fields(("type_id", "invert"))), x => EffectFields(x.AsObject())));
    }
    void Source(string kind, JsonObject o)
    {
        if (o["size"] != null)
            Tuple(o, "size", "Width, height");
        if (o["rgba"] != null)
            Tuple(o, "rgba", "R, G, B, A · 0–255");
        if (kind == "text")
        {
            Text(o, "text", "Text");
            Text(o, "font", "Font family");
            Number(o, "points", "Point size");
            Number(o, "spacing", "Tracking · em");
            Number(o, "leading", "Line height", 1.2);
            Section(o, "selectors", "Text animator stack", () => new JsonArray(), stack =>
                List(stack.AsArray(), "Range selector", () => LayerFactory.Fields(
                    ("unit","Grapheme"), ("first",0), ("last",65536), ("reverse",false),
                    ("delay",0), ("duration",500), ("stagger",60), ("smooth",true),
                    ("x",0), ("y",24), ("rotation",0), ("scale",100), ("opacity",0),
                    ("tint",0), ("color",new[] {255,212,0,255})), item =>
                {
                    var a = item.AsObject();
                    Text(a, "unit", "Range selector", "Grapheme", "Grapheme", "Word", "Line");
                    Number(a, "first", "First index");
                    Number(a, "last", "End index · exclusive", 65536);
                    Flag(a, "reverse", "Reverse");
                    Flag(a, "smooth", "Smooth", true);
                    Number(a, "delay", "Start delay · ms");
                    Number(a, "duration", "Duration · ms");
                    Number(a, "stagger", "Unit stagger · ms");
                    Field("Selector expression %", a["expression"] is {} expr ? Formula.Print(expr) : "", text =>
                    {
                        if (string.IsNullOrWhiteSpace(text)) a.Remove("expression");
                        else a["expression"]=new Formula(text, selector:true).Parse();
                    });
                    ButtonRow("Wiggly selector", "wiggle(2, 50)", () =>
                    {
                        a["expression"]=new Formula("50 + wiggle(2, 50) - selectorValue", selector:true).Parse();
                        Refresh();
                    });
                    Number(a, "x", "Initial offset X");
                    Number(a, "y", "Initial offset Y");
                    Number(a, "rotation", "Initial rotation °");
                    Number(a, "rotate_x", "Initial X rotation °");
                    Number(a, "rotate_y", "Initial Y rotation °");
                    Number(a, "depth", "Initial depth");
                    Number(a, "blur", "Initial blur · px");
                    Field("Cubic path · x,y × 4", a["path"] is JsonArray path ? Join(path) : "", value =>
                    {
                        if(string.IsNullOrWhiteSpace(value)) { a.Remove("path"); return; }
                        var points = Numbers(value);
                        if(points.Count!=8) throw new FormatException(L.T("Enter four coordinate pairs"));
                        a["path"]=points;
                    });
                    Number(a, "scale", "Initial scale %");
                    Number(a, "opacity", "Initial opacity %");
                    Number(a, "tint", "Initial tint %");
                    Tuple(a, "color", "Highlight RGBA");
                }));
            Section(o, "animator", "Text animator", () => LayerFactory.Object(LayerFactory.Fields(("motion", "Fade"), ("unit", "Grapheme"), ("duration", 1000))), node =>
            {
                var a = node.AsObject();
                Text(a, "motion", "Animation", "Fade", "Fade", "Slide", "Reveal", "Highlight", "Still");
                Text(a, "unit", "Range selector", "Grapheme", "Grapheme", "Word", "Line");
                Number(a, "duration", "Duration · ms", 1000);
                Number(a, "first", "First index");
                Number(a, "last", "End index · exclusive", 65536);
                Flag(a, "reverse", "Reverse");
                Flag(a, "smooth", "Smooth", true);
                Number(a, "distance", "Slide · width ratio", 0.1);
                Tuple(a, "color", "Highlight RGBA", "255, 212, 0, 255");
            });
        }
        if (kind is "audio" or "media")
            Text(o, "name", "Media binding");
        if (kind == "comp")
        {
            Time(o, "duration", "Duration · seconds");
            List(o["layers"]!.AsArray(), "Layer", () => LayerFactory.Title(o["layers"]!.AsArray().Select(l => l!["id"]!.GetValue<ulong>()).DefaultIfEmpty().Max() + 1), l => Layer(l.AsObject()));
        }
        if (kind == "vector")
            List(o["shapes"]!.AsArray(), "Shape", () => LayerFactory.Shape(1, vm.Width, vm.Height)["source"]!["vector"]!["shapes"]![0]!.DeepClone(), x => Shape(x.AsObject()));
    }
}
