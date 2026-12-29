using System.Globalization;
using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

namespace OakEffects;

public record ChannelSpec(string Id, string Name, double Default = 0, double Factor = 1);
public sealed class Channel(ChannelSpec spec, double value, bool onKey, bool hasKeys, bool driven) : INotifyPropertyChanged
{
    public ChannelSpec Spec => spec;
    public bool CanPick => Spec.Id is "x" or "anchor_x";
    public string Name => L.T(spec.Name);
    public double Min => Spec.Id switch { "rotation" => Math.Min(-360, Initial), "scale_x" or "scale_y" => Math.Min(0, Initial), "exposure" => -16, _ => 0 };
    public double Max => Spec.Id switch { "rotation" => Math.Max(360, Initial), "scale_x" or "scale_y" => Math.Max(300, Initial), "exposure" => 16, "saturation" => 800, "blur" => 128, _ => 100 };
    public double Initial => value * Spec.Factor;
    public bool HasSlider => Spec.Id is "scale_x" or "scale_y" or "rotation" or "opacity" or "exposure" or "saturation" or "blur";
    public string KeyIcon => driven ? "ƒ" : onKey ? "◆" : hasKeys ? "◇" : "+";
    public bool Editable => !driven;
    string input = (value * spec.Factor).ToString("0.####", CultureInfo.InvariantCulture);
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Value
    {
        get => input;
        set
        {
            if (input != value)
            {
                input = value;
                PropertyChanged?.Invoke(this, new(nameof(Value)));
            }
        }
    }
}
public sealed partial class Editor
{
    internal static readonly ChannelSpec[] Specs = [
        new("x","Position X"),new("y","Position Y"),new("scale_x","Scale X %",1,100),
        new("scale_y","Scale Y %",1,100),new("rotation","Rotation °"),new("opacity","Opacity %",1,100),
        new("anchor_x","Anchor X"),new("anchor_y","Anchor Y"),new("source_time","Source time · s"),
        new("exposure","Exposure · EV"),new("saturation","Saturation %",1,100),new("blur","Blur · px")];
    public Channel[] TransformRows { get; private set; } = [];
    public Channel[] FilterRows { get; private set; } = [];
    public IEnumerable<Channel> Channels => TransformRows.Concat(FilterRows).Concat(effectChannels);
    public string[] ChannelNames => AllSpecs.Select(s => L.T(s.Name)).ToArray();
    public string[] Modes => new[] { "Linear", "Hold", "Bézier" }.Select(L.T).ToArray();
    static readonly string[] ModeIds = ["linear", "hold", "bezier"];
    int channelIndex;
    public Channel SelectedChannel => Channels.ElementAt(channelIndex);
    public int ChannelIndex
    {
        get => channelIndex;
        set
        {
            if (value < 0 || value >= AllSpecs.Length || channelIndex == value)
                return;
            channelIndex = value;
            Notify(nameof(SelectedChannel), nameof(ChannelIndex), nameof(ModeName), nameof(ModeIndex), nameof(OnKey));
            TimelineChanged?.Invoke();
        }
    }
    internal string ActiveId => AllSpecs[channelIndex].Id;
    internal double LocalTime => Frame / Fps - Rows[Selection].Start;
    JsonArray? Track(string id) => Selected==null ? null : Owner(Selected,id)["curves"]?[LocalKey(id)]?.AsArray();
    JsonNode? AtKey(string id) => Track(id)?.FirstOrDefault(k => Math.Round((Seconds(k!["time"]!) + Rows[Selection].Start) * Fps) == Frame);
    public bool OnKey => HasLayer && AtKey(ActiveId) != null;
    public int ModeIndex => Array.IndexOf(ModeIds, AtKey(ActiveId)?["mode"]?.ToString() ?? "linear");
    public void Interpolation(int index)
    {
        if (!OnKey || index < 0 || index >= 3 || index == ModeIndex)
            return;
        var keys = Track(ActiveId)!;
        int i = keys.IndexOf(AtKey(ActiveId));
        Edit(ls =>
        {
            var track = Curve(ls[Index]!,ActiveId);
            var k = track[i]!;
            k["mode"] = ModeIds[index];
            if (index == 2 && i > 0 && k["incoming"] == null)
                k["incoming"] = new JsonArray((Seconds(track[i - 1]!["time"]!) - Seconds(k["time"]!)) / 3, 0);
            if (index == 2 && i + 1 < track.Count)
            {
                var next = track[i + 1]!;
                double third = (Seconds(next["time"]!) - Seconds(k["time"]!)) / 3;
                k["outgoing"] ??= new JsonArray(third, 0);

            }
        });
    }
    Composition? sampling;
    long sampleVersion = -1;
    void SampleChannels(bool rebuild=false,bool retain=false)
    {
        JsonNode? values = null;
        if (HasLayer && !Design.IsDesignMode)
        {
            try
            {
                if (sampleVersion != Version)
                {
                    sampling?.Dispose();
                    sampling = Composition.Load(Encoding.UTF8.GetBytes(Json));
                    sampleVersion = Version;
                }
                var (n, d) = Time(Frame / Fps);
                values = JsonNode.Parse(sampling!.Properties(n, d))![Index];
            }
            catch (Exception ex) { Status = ex.Message; }
        }
        var rows = Specs.Select(s => new Channel(s, values?[s.Id]?.GetValue<double>() ?? s.Default,
            AtKey(s.Id) != null, Track(s.Id)?.Count > 0, Selected?["expressions"]?[s.Id] != null)).ToArray();
        TransformRows = rows[..9];
        FilterRows = rows[9..];
        SampleEffects(values,rebuild,retain);
        Notify(nameof(SelectedChannel), nameof(TransformRows), nameof(FilterRows), nameof(ModeName), nameof(OnKey), nameof(ModeIndex));
    }
    static void ValidateValue(string id, double value)
    {
        if (!double.IsFinite(value) || id switch
        {
            "opacity" => value is < 0 or > 1,
            "blur" => value is < 0 or > 128,
            "exposure" => value is < -16 or > 16,
            "saturation" => value is < 0 or > 8,
            _ => false
        })
            throw new ArgumentOutOfRangeException(id);
    }
    public void ChangeChannel(Channel channel, bool toggle)
    {
        if (!HasLayer)
            return;
        if (!channel.Editable)
            throw new InvalidOperationException(L.T("Controlled by an expression"));
        if (Playing)
            Playing = false;
        var spec = channel.Spec;
        ChannelIndex = Array.IndexOf(AllSpecs, spec);
        if (toggle && AtKey(spec.Id)==null)
        {
            KeyAtCursor(false,channelIndex);
            return;
        }
        var existing = Track(spec.Id);
        var match = AtKey(spec.Id);
        int at = match == null ? -1 : existing!.IndexOf(match);
        double value = double.Parse(channel.Value, NumberStyles.Float, CultureInfo.InvariantCulture) / spec.Factor;
        ValidateValue(spec.Id, value);
        EditParameters(ls =>
        {
            var curves = Curves(ls[Index]!,spec.Id);
            var keys = Curve(ls[Index]!,spec.Id);
            if (at >= 0)
            {
                if (toggle)
                {
                    keys.RemoveAt(at);
                    if (keys.Count == 0)
                        curves.Remove(LocalKey(spec.Id));
                }
                else
                    keys[at]!["value"] = value;
                return;
            }
            var t = LocalTime;
            int insert = keys.TakeWhile(k => Seconds(k!["time"]!) < t).Count();
            keys.Insert(insert, new JsonObject { ["time"] = Stamp(t), ["value"] = value, ["mode"] = "linear" });
        });
    }
    (string Id, JsonNode Data)? copied;
    public void CopyKey()
    {
        if (AtKey(ActiveId) is not { } node)
            return;
        copied = (ActiveId, node.DeepClone());
        Status = L.T("Key copied");
    }
    public void PasteKey()
    {
        if (copied is not { } source || !HasLayer)
            return;
        if (source.Id != ActiveId)
            throw new InvalidOperationException(L.T("Paste into the same property"));
        var match = AtKey(ActiveId);
        int index = match == null ? -1 : Track(ActiveId)!.IndexOf(match);
        Edit(ls =>
        {
            var keys = Curve(ls[Index]!,ActiveId);
            var copy = source.Data.DeepClone();
            copy["time"] = Stamp(LocalTime);
            if (index >= 0)
                keys[index] = copy;
            else
                keys.Insert(keys.TakeWhile(k => Seconds(k!["time"]!) < LocalTime).Count(), copy);
        });
    }
    public void JumpKey(int direction)
    {
        if (Track(ActiveId) is not { } keys)
            return;
        Playing = false;
        var frames = keys.Select(k => (int)Math.Round((Seconds(k!["time"]!) + Rows[Selection].Start) * Fps));
        Frame = direction < 0 ? frames.LastOrDefault(f => f < Frame, Frame) : frames.FirstOrDefault(f => f > Frame, Frame);
    }
    public TitleStyle Typography { get; private set; } = null!;
    public string FontSizeText { get; set; } = "";
    public string Hex { get; set; } = "";
    void TextFields()
    {
        if (IsText)
        {
            var text = Selected!["source"]!["text"]!;
            Typography = new TitleStyle(text);
            FontSizeText = text["points"]!.ToString();
            Hex = "#" + string.Concat(text["rgba"]!.AsArray().Select(c => int.Parse(c!.ToString()).ToString("X2")));
        }
        Notify(nameof(Typography), nameof(FontSizeText), nameof(Hex));
    }
    public void ApplyText() => Edit(ls =>
    {
        var l = ls[Index]!;
        l["name"] = LayerName;
        if (!IsText)
            return;
        var text = l["source"]!["text"]!;
        var points = double.Parse(FontSizeText, CultureInfo.InvariantCulture);
        bool reflow = text["text"]!.ToString() != Caption || (text["font"]?.ToString() ?? "") != Typography.Family ||
            double.Parse(text["points"]!.ToString(), CultureInfo.InvariantCulture) != points;
        text["text"] = Caption;
        text["font"] = Typography.Family;
        text["points"] = points;
        reflow |= Typography.Write(text, points);
        if (reflow && Typography.Auto)
        {
            // Keep existing documents intact until the user actually changes typography.
            using var layout = Composition.Load(Encoding.UTF8.GetBytes(new JsonObject
            {
                ["version"] = 1, ["root"] = ls.Parent!.DeepClone()
            }.ToJsonString()));
            var bounds = layout.TextBounds(Index,0,1);
            int pad = (int)Math.Ceiling(points / 3);
            text["size"] = new JsonArray(checked(bounds.LayoutWidth + pad),checked(bounds.LayoutHeight + pad));
        }
        var rgba = Convert.FromHexString(Hex.Trim().TrimStart('#'));
        if (rgba.Length is not (3 or 4))
            throw new FormatException(L.T("Use #RRGGBB or #RRGGBBAA"));
        text["rgba"] = new JsonArray((int)rgba[0], (int)rgba[1], (int)rgba[2], rgba.Length == 4 ? (int)rgba[3] : 255);
    });
    public void MoveEffect(int index, int delta)
    {
        if (index + delta < 0 || index + delta >= Stack.Count)
            return;
        Edit(ls =>
        {
            var stack = ls[Index]!["effects"]!.AsArray();
            var item = stack[index];
            stack.RemoveAt(index);
            stack.Insert(index + delta, item);
        });
    }
}

public sealed partial class Editor
{
    bool animatedOnly;
    public bool AnimatedOnly
    {
        get => animatedOnly;
        set
        {
            animatedOnly = value;
            Notify(nameof(AnimatedOnly));
            TimelineChanged?.Invoke();
        }
    }
    public string ModeName => Modes[Math.Max(0, ModeIndex)];
    internal IEnumerable<ChannelSpec> VisibleSpecs => AllSpecs.Where(s => !animatedOnly || Track(s.Id)?.Count > 0 || s.Id == ActiveId);
    internal JsonArray? KeysOf(string id) => Track(id);
}
