using Avalonia;
using System.Text.Json.Nodes;

namespace OakEffects;

// Each branch is a normal timeline layer. A published port is distinct from
// the layer id, which keeps legacy pre-transform auxiliary inputs intact.
public sealed partial class Editor
{
    internal static ulong NodeId(JsonNode layer) => layer["id"]!.GetValue<ulong>();
    internal static ulong PortId(JsonNode layer) => layer["graph_output"]?.GetValue<ulong>() ?? 0;
    internal static ulong MainInput(JsonNode layer) =>
        (layer["source"] as JsonObject)?["branch"]?["layer"]?.GetValue<ulong>() ?? 0;
    internal static bool Routed(JsonNode layer) => layer["node_only"]?.GetValue<bool>() == true;
    internal static bool IsBranch(JsonNode layer) => (layer["source"] as JsonObject)?["branch"] != null;
    internal static JsonNode Node(JsonArray layers, ulong id) =>
        layers.Single(l => NodeId(l!) == id)!;

    static ulong Publish(JsonArray layers, JsonNode layer)
    {
        if (layer["source"]?.ToString() is "null" or "adjustment" ||
            (layer["source"] as JsonObject)?["audio"] != null)
            throw new InvalidOperationException(L.T("Choose a visual source"));
        if (PortId(layer) != 0) return PortId(layer);
        var taken = layers.SelectMany(l => new[] { NodeId(l!),PortId(l!) }).ToHashSet();
        ulong port = (1UL << 53) - 1;
        while (taken.Contains(port)) port--;
        layer["graph_output"] = port;
        return port;
    }

    internal void Route(ulong from, ulong to, int effect, string slot)
    {
        Edit(ls =>
        {
            if (from != 0 && RenderPlan.DependsOn(from,to))
                throw new InvalidOperationException(L.T("Circular node connection"));
            var target = Node(ls,to);
            var source = from == 0 ? null : Node(ls,from);
            if (source != null && ls.IndexOf(source) >= ls.IndexOf(target))
            {
                // Move a new input before its consumer, keeping track matte pairs intact.
                // The native validator checks dependency order before the edit commits.
                int index = ls.IndexOf(source);
                if (source == target || source["matte"] != null || target["matte"] != null ||
                    index+1 < ls.Count && ls[index+1]!["matte"] != null)
                    throw new InvalidOperationException(L.T("Inputs must come from lower layers"));
                ls.RemoveAt(index);
                ls.Insert(ls.IndexOf(target),source);
            }
            var port = source == null ? 0UL : Publish(ls,source);
            if (source != null) source["node_only"] = true;
            if (effect < 0)
            {
                if (!IsBranch(target)) throw new InvalidOperationException(L.T("Select a branch"));
                target["source"]!["branch"]!["layer"] = port;
            }
            else
            {
                var fx = target["effects"]![effect]!;
                if (!Descriptor(fx).Inputs.Contains(slot)) throw new InvalidOperationException("Unknown input");
                var inputs = (fx["sources"] ??= new JsonObject()).AsObject();
                if (port == 0)
                {
                    inputs.Remove(slot);
                    if (slot == "blend_in") fx["enabled"] = false;
                }
                else
                {
                    inputs[slot] = port;
                    if (slot == "blend_in") fx["enabled"] = true;
                }
            }
        });
        Selection = Layers.Count-1-Layers.IndexOf(Node(Layers,to));
    }

    internal void InsertFilter(string name, Point point, ulong from=0, ulong to=0, int input=-1, string slot="")
    {
        int index = to != 0 ? Layers.IndexOf(Node(Layers,to))
            : from != 0 ? Layers.IndexOf(Node(Layers,from))+1 : Layers.Count;
        if (to != 0 && Layers[index]!["matte"] != null) index--;
        var id = NextId;
        Edit(ls =>
        {
            var source = from == 0 ? null : Node(ls,from);
            var port = source == null ? 0UL : Publish(ls,source);
            var fx = EffectsView.NewEffect(name,this,0);
            if (fx.Remove("sources")) fx["enabled"] = false;
            var branch = new JsonObject
            {
                ["id"]=id, ["name"]=EffectName(name),
                ["source"]=new JsonObject { ["branch"]=new JsonObject { ["layer"]=port } },
                ["effects"]=new JsonArray(fx), ["graph_position"]=new JsonArray(point.X,point.Y)
            };
            if (source == null || to != 0) branch["node_only"]=true;
            else source["node_only"]=true;
            ls.Insert(index,branch);
            if (to == 0) return;
            var target = Node(ls,to);
            var output = Publish(ls,branch);
            if (input == -1) target["source"]!["branch"]!["layer"]=output;
            else target["effects"]![input]!["sources"]![slot]=output;
        },Layers.Count-index);
        SelectOnly(Layers.Count-1-Layers.IndexOf(Node(Layers,id)));
    }

    internal ulong Branch(ulong from, string? effect = null, ulong blend = 0, Point? position = null)
    {
        var id = NextId;
        if (effect is "Merge" or "KeyMix" && (blend == 0 || blend == from))
            throw new InvalidOperationException(L.T("Select two images to merge"));
        Edit(ls =>
        {
            var source = Node(ls,from);
            var port = Publish(ls,source);
            var branch = new JsonObject
            {
                ["id"] = id, ["name"] = effect == null ? L.T("Branch") : EffectName(effect),
                ["source"] = new JsonObject { ["branch"] = new JsonObject { ["layer"] = port } }
            };
            if (effect != null)
            {
                var fx = EffectsView.NewEffect(effect,this,blend == 0 ? null : Publish(ls,Node(ls,blend)));
                branch["effects"] = new JsonArray(fx);
            }
            if (position is Point p) branch["graph_position"] = new JsonArray(p.X,p.Y);
            // Inserting a filter replaces the source's direct contribution.
            // Explicit forks leave the source in place until connected.
            if (effect != null)
            {
                source["node_only"] = true;
                if (blend != 0) Node(ls,blend)["node_only"] = true;
            }
            else branch["node_only"] = true;
            ls.Add((JsonNode)branch);
        },0);
        return id;
    }

    internal Point? OutputPosition => Root["graph_output_position"] is JsonArray p
        ? new Point(p[0]!.GetValue<double>(),p[1]!.GetValue<double>()) : null;

    internal void GraphLayout(IReadOnlyDictionary<ulong,Point> positions, Point? output = null, bool reset = false)
    {
        var next = doc.DeepClone().AsObject();
        var ls = Resolve(next)["layers"]!.AsArray();
        var scene = ls.Parent!.AsObject();
        if (reset) scene.Remove("graph_output_position");
        else if (output is Point pos) scene["graph_output_position"] = new JsonArray(pos.X,pos.Y);
        foreach (var layer in ls)
            if (positions.TryGetValue(NodeId(layer!),out var p))
                layer!["graph_position"] = new JsonArray(p.X,p.Y);
        if (JsonNode.DeepEquals(doc,next)) return;
        baselines.TryAdd(sceneIndex,doc);
        doc = next;
        UpdateDirty();
        Committed?.Invoke();
    }

    internal void SendToOutput(ulong id, bool send) => Edit(ls => Node(ls,id)["node_only"] = !send);

    internal void RemoveNodes(IReadOnlyCollection<ulong> ids) => EditCore(ls =>
    {
        var ports = ls.Where(l => ids.Contains(NodeId(l!))).Select(l => PortId(l!)).Where(x => x != 0).ToHashSet();
        var restore = new HashSet<ulong>();
        for (int i = ls.Count-1; i >= 0; i--)
        {
            var layer = ls[i]!;
            if (!ids.Contains(NodeId(layer))) continue;
            restore.Add(MainInput(layer));
            foreach (var fx in layer["effects"]?.AsArray() ?? [])
                if (fx!["sources"]?["blend_in"] is JsonNode blend) restore.Add(blend.GetValue<ulong>());
            if (i+1 < ls.Count) ls[i+1]!.AsObject().Remove("matte");
            ls.RemoveAt(i);
        }
        restore.Remove(0);
        foreach (var layer in ls)
        {
            if (layer!["parent"] is JsonNode parent && ids.Contains(parent.GetValue<ulong>()))
                layer.AsObject().Remove("parent");
            restore.Remove(MainInput(layer));
            if (ports.Contains(MainInput(layer))) layer["source"]!["branch"]!["layer"] = 0UL;
            foreach (var fx in layer["effects"]?.AsArray() ?? [])
            {
                if (fx!["sources"] is not JsonObject inputs) continue;
                foreach (var (key,value) in inputs.ToArray())
                {
                    var id = value!.GetValue<ulong>();
                    restore.Remove(id);
                    if (!ports.Contains(id) && !ids.Contains(id)) continue;
                    inputs.Remove(key);
                    if (key == "blend_in") fx["enabled"] = false;
                }
            }
        }
        foreach (var layer in ls)
            if (restore.Contains(PortId(layer!))) layer!["node_only"] = false;
    },null,null,afterValidation:()=>
    {
        if (notes.TryGetValue(SceneKey,out var data))
            foreach (var id in ids)
            {
                var key=NoteKey(id);
                foreach (var existing in data.Keys.Where(k=>k==key || k.StartsWith(key+"/",StringComparison.Ordinal)).ToArray())
                    data.Remove(existing);
            }
    });

    internal string PreviewNode(ulong id,bool before=false)
    {
        var preview = JsonNode.Parse(Json)!.AsObject();
        var ls = preview["root"]!["layers"]!.AsArray();
        var selected = Node(ls,id);
        if (before && selected["effects"] is JsonArray stack)
            foreach (var fx in stack) fx!["enabled"]=false;
        if (ls.IndexOf(selected)+1 < ls.Count) ls[ls.IndexOf(selected)+1]!.AsObject().Remove("matte");
        foreach (var layer in ls) layer!["node_only"] = layer != selected;
        // Keep other layers for parenting and expressions even if later
        // layers are not needed as image sources.
        return preview.ToJsonString();
    }
}
