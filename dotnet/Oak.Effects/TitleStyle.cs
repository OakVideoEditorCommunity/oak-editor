using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Oak.Application;

namespace OakEffects;

public sealed class TitleStyle
{
    static readonly string[] MotionIds = ["Still","Fade","Slide","Reveal","Highlight"];
    static readonly string[] UnitIds = ["Grapheme","Word","Line"];
    static readonly Lazy<string[]> Installed = new(() => FontManager.Current.SystemFonts.Select(f => f.Name).ToArray());
    readonly CaptionTypography.Family[] families;
    public string[] Fonts { get; }
    public int Font { get; set; }
    public string Family => families[Math.Max(Font,0)].Name;
    public string[] Horizontal => [L.T("Left aligned"),L.T("Centered"),L.T("Right aligned")];
    public string[] Vertical => [L.T("Top aligned"),L.T("Middle aligned"),L.T("Bottom aligned")];
    public string[] Motions => Labels.Motions;
    public string[] Units => Labels.Units;
    public int Align { get; set; }
    public int VerticalAlign { get; set; }
    public bool Auto { get; set; }
    public string Width { get; set; }
    public string Height { get; set; }
    public string Weight { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public string Tracking { get; set; }
    public string Leading { get; set; }
    public bool Outline { get; set; }
    public bool Glow { get; set; }
    public string StrokePx { get; set; }
    public string GlowPx { get; set; }
    public string StrokeColor { get; set; }
    public string GlowColor { get; set; }
    public string Background { get; set; }
    public int Motion { get; set; }
    public int Unit { get; set; }
    public string Duration { get; set; }
    public bool Reverse { get; set; }
    public bool Substitute { get; set; }
    public string Arguments { get; set; }

    static string Color(JsonNode? n, string fallback) => n == null ? fallback :
        "#" + string.Concat(n.AsArray().Select(c => int.Parse(c!.ToString()).ToString("X2")));
    static JsonArray Rgba(string value)
    {
        var b = Convert.FromHexString(value.Trim().TrimStart('#'));
        if (b.Length is not (3 or 4)) throw new FormatException(L.T("Use #RRGGBB or #RRGGBBAA"));
        return new JsonArray((int)b[0],(int)b[1],(int)b[2],b.Length == 4 ? (int)b[3] : 255);
    }
    static double Number(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    internal TitleStyle(JsonNode t)
    {
        string family = t["font"]?.ToString() ?? "";
        families = CaptionTypography.Families(Installed.Value, family);
        Fonts = families.Select(f => f.Name.Length == 0 ? L.T("Default font") :
            f.Missing ? f.Name + " (" + L.T("Not installed") + ")" : f.Name).ToArray();
        Font = Array.FindIndex(families,f => f.Name == family);
        Align = t["align"]?.GetValue<int>() ?? 0;
        VerticalAlign = t["valign"]?.GetValue<int>() ?? 0;
        Auto = t["auto_size"]?.GetValue<bool>() ?? true;
        Width = t["size"]![0]!.ToString();
        Height = t["size"]![1]!.ToString();
        Weight = t["weight"]?.ToString() ?? "400";
        Italic = t["italic"]?.GetValue<bool>() ?? false;
        Underline = t["underline"]?.GetValue<bool>() ?? false;
        Tracking = t["spacing"]?.ToString() ?? "0";
        Leading = t["leading"]?.ToString() ?? "1.2";
        var e = t["appearance"];
        double em = Number(t["points"]!.ToString()) / .75;
        string Pixels(string key, double fallback) => (e?[key] is { } n ? Number(n.ToString()) * em : fallback).ToString(CultureInfo.InvariantCulture);
        StrokePx = Pixels("stroke",2);
        GlowPx = Pixels("glow",6);
        Outline = t["outline_enabled"]?.GetValue<bool>() ?? (e?["stroke"] != null && Number(StrokePx)>0);
        Glow = t["glow_enabled"]?.GetValue<bool>() ?? (e?["glow"] != null && Number(GlowPx)>0);
        Background = Color(e?["background"],"#00000000");
        StrokeColor = Color(e?["stroke_color"],"#000000FF");
        GlowColor = Color(e?["glow_color"],"#FFFFFFB4");
        var a = t["animator"];
        Motion = Array.IndexOf(MotionIds,a?["motion"]?.ToString() ?? "Still");
        Unit = Array.IndexOf(UnitIds,a?["unit"]?.ToString() ?? "Word");
        Duration = a?["duration"]?.ToString() ?? "1000";
        Reverse = a?["reverse"]?.GetValue<bool>() ?? false;
        Substitute = t["args"] != null;
        Arguments = Substitute ? string.Join("\n",t["args"]!.AsArray().Select(x=>x!.ToString())) : "";
    }

    internal bool Write(JsonNode t, double points)
    {
        var before = t.ToJsonString();
        t["weight"] = int.Parse(Weight);
        t["italic"] = Italic;
        t["underline"] = Underline;
        t["spacing"] = Number(Tracking);
        t["leading"] = Number(Leading);
        t["auto_size"] = Auto;
        t["outline_enabled"] = Outline;
        t["glow_enabled"] = Glow;
        var e = t["appearance"] ??= new JsonObject();
        e["stroke"] = Number(StrokePx) * .75 / points;
        e["glow"] = Number(GlowPx) * .75 / points;
        e["stroke_color"] = Rgba(StrokeColor);
        e["glow_color"] = Rgba(GlowColor);
        e["background"] = Rgba(Background);
        t["args"] = Substitute ? new JsonArray(Arguments.ReplaceLineEndings("\n").Split('\n').Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()) : null;
        if (!Auto) t["size"] = new JsonArray(int.Parse(Width),int.Parse(Height));
        bool reflow = Auto && before != t.ToJsonString();
        t["align"] = Align;
        t["valign"] = VerticalAlign;
        if (Motion != 0 || t["animator"] != null)
        {
            var a = t["animator"] ??= new JsonObject();
            a["motion"] = MotionIds[Motion];
            a["unit"] = UnitIds[Unit];
            a["duration"] = long.Parse(Duration);
            a["reverse"] = Reverse;
        }
        return reflow;
    }
}
