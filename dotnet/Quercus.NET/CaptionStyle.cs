using System.Text.Json.Nodes;

namespace Quercus;

public enum CaptionMotion { Still, Fade, Slide, Reveal, Highlight }
public enum CaptionUnit { Grapheme, Word, Line }

public sealed record CaptionStyle
{
    public string Font { get; init; } = "";
    public int Weight { get; init; } = 400;
    public double Size { get; init; } = .05;
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public string Color { get; init; } = "FFFFFFFF";
    public string Background { get; init; } = "00000000";
    public double Stroke { get; init; }
    public string StrokeColor { get; init; } = "000000FF";
    public double Glow { get; init; }
    public bool Bypass { get; init; }
    public CaptionMotion Motion { get; init; }
    public CaptionUnit Unit { get; init; } = CaptionUnit.Word;
    public long Duration { get; init; } = 12;
    public bool Reverse { get; init; }

    /// <summary>Encode a caption color in its persisted hexadecimal representation.</summary>
    private static string Hex(JsonNode? value, string fallback) => value == null ? fallback :
        Convert.ToHexString(value.AsArray().Select(n => n!.GetValue<byte>()).ToArray());

    /// <summary>Recover normalized channels from a stored caption color.</summary>
    private static JsonArray Rgba(string hex)
    {
        if (hex.Length != 8) throw new FormatException("RRGGBBAA");
        var array = new JsonArray();
        foreach (byte component in Convert.FromHexString(hex)) array.Add((JsonNode)component);
        return array;
    }

    /// <summary>Decode the stored caption style fields.</summary>
    internal static CaptionStyle Read(JsonNode style)
    {
        var fx = style["effects"];
        var animation = style["animation"];
        return new()
        {
            Font = (string?)style["font"] ?? "", Weight = (int?)style["weight"] ?? 400,
            Size = (double?)style["size"] ?? .05, Italic = (bool?)style["italic"] ?? false,
            Underline = (bool?)style["underline"] ?? false, Color = Hex(style["rgba"], "FFFFFFFF"),
            Background = Hex(fx?["background"], "00000000"), Stroke = (double?)fx?["stroke"] ?? 0,
            Glow = (double?)fx?["glow"] ?? 0, Bypass = (bool?)fx?["bypass"] ?? false,
            StrokeColor = Hex(fx?["stroke_color"], "000000FF"),
            Motion = Enum.Parse<CaptionMotion>((string?)animation?["motion"] ?? "Still"),
            Unit = Enum.Parse<CaptionUnit>((string?)animation?["unit"] ?? "Word"),
            Duration = (long?)animation?["duration"] ?? 12, Reverse = (bool?)animation?["reverse"] ?? false
        };
    }

    /// <summary>Serialize style attributes for a track or cue.</summary>
    internal void Write(JsonNode style)
    {
        if (Font.Contains('\0') || Weight is < 1 or > 1000 || Size is not (> 0 and <= 1) ||
            Stroke is not (>= 0 and <= 2) || Glow is not (>= 0 and <= 2) || Duration <= 0 ||
            !Enum.IsDefined(Motion) || !Enum.IsDefined(Unit)) throw new ArgumentException("Invalid caption style");
        style["font"] = Font;
        style["weight"] = Weight;
        style["size"] = Size;
        style["italic"] = Italic;
        style["underline"] = Underline;
        style["rgba"] = Rgba(Color);
        var fx = style["effects"] ??= new JsonObject();
        fx["background"] = Rgba(Background);
        fx["stroke"] = Stroke;
        fx["stroke_color"] = Rgba(StrokeColor);
        fx["glow"] = Glow;
        fx["bypass"] = Bypass;
        var animation = style["animation"] ??= new JsonObject();
        animation["motion"] = Motion.ToString();
        animation["unit"] = Unit.ToString();
        animation["duration"] = Duration;
        animation["reverse"] = Reverse;
    }
}

public sealed partial class Captions
{
    /// <summary>Read the shared style reference for a track, if present.</summary>
    public string? StyleLink(int track) => (string?)root["tracks"]![track]!["link"];

    /// <summary>Break the style link for an editable track.</summary>
    public Captions DetachStyle(int track)
    {
        if (Tracks[track].Locked) throw new InvalidOperationException("Track locked");
        if (StyleLink(track) == null) throw new InvalidOperationException("No style link");
        var copy = root.DeepClone();
        copy["tracks"]![track]!["link"] = null;
        return new(copy);
    }

    /// <summary>Resolve cue overrides against the track style.</summary>
    public CaptionStyle Style(int track, Guid? cue = null)
    {
        var row = root["tracks"]![track]!;
        var local = cue.HasValue ? row["cues"]![CueIndex(Tracks[track], cue.Value)]!["style"] : null;
        return CaptionStyle.Read(local ?? row["style"]!);
    }

    /// <summary>Apply or clear a style override without mutating locked captions.</summary>
    public Captions SetStyle(int track, Guid? cue, CaptionStyle? style)
    {
        if (Tracks[track].Locked) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        var row = copy["tracks"]![track]!;
        if (cue.HasValue)
        {
            var target = row["cues"]![CueIndex(Tracks[track], cue.Value)]!;
            if (style == null) target["style"] = null;
            else style.Write(target["style"] ??= row["style"]!.DeepClone());
        }
        else
        {
            ArgumentNullException.ThrowIfNull(style);
            if (row["link"] != null) throw new InvalidOperationException("Linked track style");
            style.Write(row["style"]!);
        }
        return new(copy);
    }
}
