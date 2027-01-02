using System.Text.Json.Nodes;

namespace OakEffects;

public sealed partial class Editor
{
    // Session preference. Existing tracks remain animated regardless of this switch.
    bool autoKey;
    public bool AutoKey
    {
        get=>autoKey;
        set
        {
            if (autoKey==value) return;
            autoKey=value;
            Notify(nameof(AutoKey),nameof(AutoBrush));
            foreach (var c in Channels) c.SetAuto(value);
            foreach (var input in Stack.SelectMany(row=>row.Inputs)) input.SetAuto(value);
        }
    }
    public Avalonia.Media.IBrush AutoBrush => AutoKey ? Avalonia.Media.Brushes.Orange : Avalonia.Media.Brushes.Silver;
    public bool LinkScale {get;set;}
    internal static string KeyHint(string icon,bool auto) => L.T(icon switch
    {
        "ƒ"=>"Expression drives this value",
        "◆"=>"Edit the current key · Click to remove it",
        "◇"=>"Editing inserts a key on this curve",
        _ when auto=>"Editing starts animation",
        _=>"Editing changes the static value · Click to add a key"
    });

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

    void FinishRemoval(JsonNode layer, string id,int row=-1)
    {
        var curves = Curves(layer,id);
        if (curves[LocalKey(id)] is not JsonArray { Count: 0 }) return;
        curves.Remove(LocalKey(id));
        if (row>=0 && row!=Selection)
        {
            SetBase(layer,id,SampleRow(row,id));
            return;
        }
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
