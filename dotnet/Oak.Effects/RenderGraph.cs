using System.Text.Json.Nodes;
using static OakEffects.Editor;

namespace OakEffects;

// A render edge addresses a stable output, never a timeline row. The layer
// array remains the serialized stack and determines final compositing order.
internal sealed class RenderGraph
{
    internal record Input(ulong Source, int Effect, string Key);
    internal record Pass(ulong Id, ulong Port, int Layer, bool Output, Input[] Inputs);
    internal readonly List<Pass> Passes = [];
    readonly Dictionary<ulong,Pass> producers = [];

    internal RenderGraph(Editor editor, JsonArray layers)
    {
        for (int i=0;i<layers.Count;i++)
        {
            var layer = layers[i]!;
            List<Input> inputs = [];
            if (IsBranch(layer)) inputs.Add(new(MainInput(layer),-1,""));
            if (layer["effects"] is JsonArray effects)
                for (int n=0;n<effects.Count;n++)
                    foreach (var key in editor.Descriptor(effects[n]!).Inputs)
                        inputs.Add(new(effects[n]!["sources"]?[key]?.GetValue<ulong>() ?? 0,n,key));
            if (layer["matte"] != null && i>0) inputs.Add(new(NodeId(layers[i-1]!),-2,""));
            bool output = !Routed(layer) && (i+1 == layers.Count || layers[i+1]!["matte"] == null)
                && layer["enabled"]?.GetValue<bool>() != false && layer["source"]?.ToString() != "null"
                && (layer["source"] as JsonObject)?["audio"] == null;
            var pass = new Pass(NodeId(layer),PortId(layer),i,output,inputs.ToArray());
            Passes.Add(pass);
            producers[pass.Id] = pass;
            if (pass.Port != 0) producers[pass.Port] = pass;
        }
    }

    internal bool DependsOn(ulong node, ulong source)
    {
        var pending = new Stack<ulong>();
        var visited = new HashSet<ulong>();
        pending.Push(node);
        while (pending.TryPop(out var id))
        {
            if (!producers.TryGetValue(id,out var pass) || !visited.Add(pass.Id)) continue;
            if (pass.Id == source) return true;
            foreach (var input in pass.Inputs)
                if (input.Source != 0) pending.Push(input.Source);
        }
        return false;
    }
}
