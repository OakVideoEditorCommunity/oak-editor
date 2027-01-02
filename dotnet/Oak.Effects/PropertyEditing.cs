using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    // Session preference. Existing tracks remain animated regardless of this switch.
    public bool AutoKey { get; set; }

    void SetBase(JsonNode layer, string id, double value)
    {
        var owner = Owner(layer,id);
        var key = LocalKey(id);
        if (owner == layer)
            (layer["base_values"] ??= new JsonObject())[key] = value;
        else if (key.EndsWith(']') && key.LastIndexOf('[') is int i && i > 0 &&
                 int.TryParse(key[(i+1)..^1],out int axis))
            owner["vectors"]![key[..i]]![axis] = value;
        else
            (owner["params"] ??= new JsonObject())[key] = value;
    }

    void FinishRemoval(JsonNode layer, string id)
    {
        var curves = Curves(layer,id);
        if (curves[LocalKey(id)] is not JsonArray { Count: 0 }) return;
        curves.Remove(LocalKey(id));
        var channel = Channels.Single(c => c.Spec.Id == id);
        SetBase(layer,id,channel.Initial/channel.Spec.Factor);
    }

    void WriteProperty(JsonNode layer, string id, double value)
    {
        ValidateValue(id,value);
        if (Track(id) is not { Count: >0 } && !AutoKey)
        {
            SetBase(layer,id,value);
            return;
        }
        var keys = Curve(layer,id);
        if (AtKey(id) is {} key)
        {
            keys[Track(id)!.IndexOf(key)]!["value"] = value;
            return;
        }
        if (keys.Count == 0 && LocalTime > .5/Fps)
        {
            var c = Channels.Single(c=>c.Spec.Id==id);
            Put(keys,new JsonObject { ["time"]=Stamp(0), ["value"]=c.Initial/c.Spec.Factor, ["mode"]="linear" },false);
        }
        Put(keys,new JsonObject { ["time"]=Stamp(LocalTime), ["value"]=value, ["mode"]="linear" },false);
    }
}
