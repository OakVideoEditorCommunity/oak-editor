using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    internal JsonNode RowLayer(int row) => Layers[Layers.Count-1-row]!;
    internal JsonArray? RowKeys(int row,string id) =>
        Owner(RowLayer(row),id)["curves"]?[LocalKey(id)]?.AsArray();

    internal IEnumerable<ChannelSpec> RowSpecs(int row)
    {
        if (row==Selection) return AllSpecs;
        var result = Specs.ToList();
        if (RowLayer(row)["effects"] is JsonArray effects)
            for (int i=0;i<effects.Count;i++)
                if (effects[i]!["curves"] is JsonObject curves)
                    foreach (var (key,track) in curves)
                        if (track is JsonArray {Count:>0})
                            result.Add(new(Fx(i,key),$"{i+1}·{key}",0,
                                RampStops.IsSlot(key) && key.EndsWith("_pos_in",StringComparison.Ordinal) ? 100 : 1));
        return result;
    }

    JsonNode? samples;
    (long,int) sampleAt = (-1,-1);
    internal double SampleRow(int row,string id)
    {
        if (sampleAt!=(Version,Frame) && sampling!=null)
        {
            var (n,d)=Time(Frame/Fps);
            samples=JsonNode.Parse(sampling.Properties(n,d));
            sampleAt=(Version,Frame);
        }
        return samples?[Layers.Count-1-row]?[id]?.GetValue<double>() ??
            Specs.FirstOrDefault(s=>s.Id==id)?.Default ?? 0;
    }

    internal Channel RowChannel(int row,ChannelSpec spec)
    {
        if (row==Selection) return Channels.First(c=>c.Spec.Id==spec.Id);
        var keys=RowKeys(row,spec.Id);
        return new(spec,SampleRow(row,spec.Id),
            keys?.Any(k=>Math.Round((Seconds(k!["time"]!)+Rows[row].Start)*Fps)==Frame)==true,
            keys?.Count>0,RowLayer(row)["expressions"]?[spec.Id]!=null);
    }
}
