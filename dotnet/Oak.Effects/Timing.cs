using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    internal static IEnumerable<JsonArray> TracksOf(JsonNode layer)
    {
        if (layer["curves"] is JsonObject curves)
            foreach (var track in curves)
                yield return track.Value!.AsArray();
        if (layer["effects"] is JsonArray effects)
            foreach (var effect in effects)
                if (effect!["curves"] is JsonObject tracks)
                    foreach (var curve in tracks)
                        yield return curve.Value!.AsArray();
        if (layer["masks"] is JsonArray masks)
            foreach (var mask in masks)
                yield return mask!["keys"]!.AsArray();
        if (layer["source"] is JsonObject source && source["vector"]?["shapes"] is JsonArray shapes)
            foreach (var shape in shapes)
            {
                if (shape!["operators"] is JsonArray ops)
                    foreach (var op in ops)
                        if (op!["keys"] is JsonArray track)
                            yield return track;
                foreach (var contour in shape!["contours"]!.AsArray())
                    yield return contour!["keys"]!.AsArray();
            }
    }
    static JsonArray Stamp(double time)
    {
        var (n, d) = Time(time);
        return new JsonArray(n, d);
    }
    internal void Retime(string mode, double delta, double key, string? channel = null)
    {
        if (!HasLayer || Math.Abs(delta) < 1e-9)
            return;
        var row = Rows[Selection];
        Edit(ls =>
        {
            var layer = ls[Index]!;
            if (mode == "Key")
            {
                foreach (var track in channel == null ? TracksOf(layer) : new[] { layer["curves"]![channel]!.AsArray() })
                {
                    var item = track.FirstOrDefault(k => Math.Abs(Seconds(k!["time"]!) + row.Start - key) < 1e-6);
                    if (item == null)
                        continue;
                    var time = key - row.Start + delta;
                    track.Remove(item);
                    item["time"] = Stamp(time);
                    track.Insert(track.TakeWhile(k => Seconds(k!["time"]!) < time).Count(), item);
                }
                return;
            }
            var start = row.Start + (mode == "Out" ? 0 : delta);
            var end = row.End + (mode == "In" ? 0 : delta);
            if (end <= start)
                throw new InvalidOperationException("The out point must follow the in point");
            layer["start"] = Stamp(start);
            layer["end"] = Stamp(end);
            if (mode == "In")
            {
                if (layer["markers"] is JsonArray marks)
                    for (int i = 0; i < marks.Count; i++)
                        marks[i] = Stamp(Seconds(marks[i]!) - delta);
                double offset = layer["source_in"] is { } source ? Seconds(source) : 0;
                layer["source_in"] = Stamp(offset + delta);
                foreach (var track in TracksOf(layer))
                    foreach (var k in track)
                        k!["time"] = Stamp(Seconds(k["time"]!) - delta);
            }
        });
    }
}
