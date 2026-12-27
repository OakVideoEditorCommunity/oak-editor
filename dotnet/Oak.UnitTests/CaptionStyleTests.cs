using Quercus;
using Xunit;

public class CaptionStyleTests
{
    private static Captions Start => Captions.Decode("""{"tracks":[]}"""u8).AddTrack("A").Insert(0, 1, 5, "Hello");

    /// <summary>Protect shared styles until the track is detached.</summary>
    [Fact]
    public void LinkedTrackNeedsExplicitDetach()
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(Start.Encode())!;
        var track = json["tracks"]![0]!;
        track["link"] = "Dialogue";
        track["style"]!["spacing"] = .123;
        var doc = Captions.Decode(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()));
        Assert.Equal("Dialogue", doc.StyleLink(0));
        Assert.Throws<InvalidOperationException>(() => doc.SetStyle(0, null, new()));
        Assert.Throws<InvalidOperationException>(() => doc.Configure(0, true, true, 0).DetachStyle(0));
        var local = doc.SetStyle(0, doc.Tracks[0].Cues[0].Id, new());
        Assert.Equal("Dialogue", local.StyleLink(0));
        var detached = local.DetachStyle(0);
        Assert.Null(detached.StyleLink(0));
        Assert.Throws<InvalidOperationException>(() => detached.DetachStyle(0));
        var result = System.Text.Json.Nodes.JsonNode.Parse(detached.SetStyle(0, null, new()).Encode())!;
        Assert.Equal(.123, result["tracks"]![0]!["style"]!["spacing"]!.GetValue<double>());
    }

    /// <summary>Restore inherited style after clearing an override.</summary>
    [Fact]
    public void LocalOverrideAndReset()
    {
        var doc = Start;
        var id = doc.Tracks.Single().Cues.Single().Id;
        var basic = new CaptionStyle();
        Assert.Equal(basic, doc.Style(0, id));
        var style = basic with { Font = "中文", Weight = 700, Size = .08, Italic = true, Underline = true,
            Background = "FFEEDD80", Color = "FE0000FF", Stroke = .5, Glow = .2, StrokeColor = "AAEE99BB",
            Motion = CaptionMotion.Highlight, Unit = CaptionUnit.Grapheme, Duration = 18, Reverse = true };
        var styled = doc.SetStyle(0, null, style);
        Assert.Equal(style, styled.Style(0, id));
        Assert.Equal(style, Captions.Decode(styled.Encode()).Style(0));
        var local = styled.SetStyle(0, id, basic);
        Assert.Equal(style, local.Style(0));
        Assert.Equal(basic, local.Style(0, id));
        Assert.Equal(style, local.SetStyle(0, id, null).Style(0, id));
        Assert.Throws<InvalidOperationException>(() => styled.Configure(0, true, true, 1).SetStyle(0, id, style));
        Assert.Throws<ArgumentNullException>(() => doc.SetStyle(0, null, null));
        Assert.Throws<FormatException>(() => doc.SetStyle(0, null, style with { Color = "A" }));
        Assert.Throws<FormatException>(() => doc.SetStyle(0, null, style with { Color = "1234567!" }));
        foreach (var invalid in new[]
        {
            style with { Font = "\0" }, style with { Weight = 0 }, style with { Weight = 1001 },
            style with { Size = double.NaN }, style with { Size = 2 }, style with { Stroke = -1 },
            style with { Stroke = 3 }, style with { Glow = -1 }, style with { Glow = 3 },
            style with { Duration = 0 }, style with { Unit = (CaptionUnit)9 }, style with { Motion = (CaptionMotion)9 }
        }) Assert.Throws<ArgumentException>(() => doc.SetStyle(0, null, invalid));
    }
}
