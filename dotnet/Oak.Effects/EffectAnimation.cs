using System.Text.Json.Nodes;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OakEffects;

public sealed partial class Editor
{
    internal ChannelSpec[] AllSpecs { get; private set; } = Specs;
    Channel[] effectChannels = [];
    static string Fx(int index,string key) => $"fx:{index}:{key}";
    static string Lane(string key,int axis) => axis<0 ? key : $"{key}[{axis}]";
    static string LocalKey(string id) => id.StartsWith("fx:",StringComparison.Ordinal) ? id.Split(':',3)[2] : id;
    static JsonNode Owner(JsonNode layer,string id) => id.StartsWith("fx:",StringComparison.Ordinal)
        ? layer["effects"]![int.Parse(id.Split(':',3)[1],CultureInfo.InvariantCulture)]! : layer;
    static JsonObject Curves(JsonNode layer,string id) =>
        (Owner(layer,id)["curves"] ??= new JsonObject()).AsObject();

    void SampleEffects(JsonNode? values,bool rebuild,bool retain)
    {
        var list=new List<ChannelSpec>();
        var effects=Selected?["effects"] as JsonArray;
        bool animated=effects?.Any(e=>e?["curves"] is JsonObject { Count: >0 })==true;
        bool replace=!retain && (rebuild || animated);
        if (replace)
        {
            Stack=effects?.Select((item,i)=>{
                var fx=item!;
                if (fx["curves"] is JsonObject tracks)
                {
                    fx=fx.DeepClone();
                    foreach (var (key,_) in tracks)
                    {
                        if (values?[Fx(i,key)] is not {} sample) continue;
                        if (fx["params"]?[key]!=null) fx["params"]![key]=sample.DeepClone();
                        else if (key.LastIndexOf('[') is int j && j>0 && key.EndsWith(']') &&
                            int.TryParse(key[(j+1)..^1],out int axis))
                            fx["vectors"]![key[..j]]![axis]=sample.DeepClone();
                    }
                }
                var row=Describe(fx,i);
                foreach (var input in row.Inputs) input.KeyIcon=EffectIcon(i,input.Key,input.Component);
                return row;
            }).ToArray() ?? [];
        }
        if (animated)
        foreach (var row in Stack)
        {
            if (effects![row.Index]!["curves"] is not JsonObject curves) continue;
            foreach (var (key,track) in curves)
            {
                if (track is not JsonArray {Count:>0}) continue;
                var input=row.Inputs.FirstOrDefault(a=>Lane(a.Key,a.Component)==key);
                string label=input?.Label ?? key;
                if (input==null)
                {
                    int j=key.LastIndexOf('[');
                    string name=j>0 ? key[..j] : key;
                    label=row.Colors.GetValueOrDefault(name,name);
                    if (RampStops.IsSlot(name))
                    {
                        int slot=name[4]-'0';
                        label=Labels.Format("ramp.stop.index","Stop {0}",slot+1);
                        if (j<0) label+=" %";
                    }
                    if (j>0 && int.TryParse(key[(j+1)..^1],out int axis) && axis is >=0 and <4)
                        label+=" "+"RGBA"[axis];
                }
                list.Add(new(Fx(row.Index,key),$"{row.Index+1}·{row.Name} {label}",0,
                    RampStops.IsSlot(key) && key.EndsWith("_pos_in",StringComparison.Ordinal) ? 100 : 1));
            }
        }
        var next=Specs.Concat(list).ToArray();
        bool changed=!next.SequenceEqual(AllSpecs);
        var active=ActiveId;
        AllSpecs=next;
        channelIndex=Math.Max(0,Array.FindIndex(next,s=>s.Id==active));
        effectChannels=list.Select(s=>new Channel(s,Scalar(values?[s.Id]),AtKey(s.Id)!=null,true,false)).ToArray();
        if (changed)
        {
            int saved=channelIndex;
            Notify(nameof(ChannelNames));
            channelIndex=saved;
            Notify(nameof(ChannelIndex));
        }
        if (replace) Notify(nameof(Stack));
    }

    internal string EffectIcon(int index,string key,int axis=-1)
    {
        var id=Fx(index,Lane(key,axis));
        return AtKey(id)!=null ? "◆" : Track(id)?.Count>0 ? "◇" : "+";
    }

    internal void WriteFx(JsonNode fx,string key,double value,int axis=-1,JsonArray? defaults=null,
        bool toggle=false,bool hold=false)
    {
        if (!double.IsFinite(value)) throw new InvalidDataException("Non-finite effect value");
        string lane=Lane(key,axis);
        var keys=fx["curves"]?[lane] as JsonArray;
        bool animate=toggle || keys?.Count>0;
        if (axis<0)
        {
            var p=fx["params"] ??= new JsonObject();
            if (!animate || p[key]==null) p[key]=value;
        }
        else
        {
            var vectors=fx["vectors"] ??= new JsonObject();
            var v=vectors[key] ??= defaults!.DeepClone();
            if (!animate) v[axis]=value;
        }
        if (!animate) return;
        var tracks=(fx["curves"] ??= new JsonObject()).AsObject();
        keys ??= (tracks[lane]=new JsonArray()).AsArray();
        var existing=keys.FirstOrDefault(k=>Math.Round((Seconds(k!["time"]!)+Rows[Selection].Start)*Fps)==Frame);
        if (existing!=null)
        {
            if (!toggle) existing["value"]=value;
            else
            {
                keys.Remove(existing);
                if (keys.Count==0)
                {
                    tracks.Remove(lane);
                    WriteFx(fx,key,value,axis,defaults);
                }
            }
        }
        else Put(keys,new JsonObject { ["time"]=Stamp(LocalTime),["value"]=value,["mode"]=hold?"hold":"linear" },true);
    }

    internal void WriteFxVector(JsonNode fx,string key,JsonArray vector)
    {
        for(int i=0;i<vector.Count;i++) WriteFx(fx,key,Scalar(vector[i]),i,vector);
    }

    internal void ToggleEffect(int index,string key,double value,int axis=-1,JsonArray? vector=null,bool hold=false)
    {
        Edit(ls=>WriteFx(ls[Index]!["effects"]![index]!,key,value,axis,vector,true,hold));
        ChannelIndex=Array.FindIndex(AllSpecs,s=>s.Id==Fx(index,Lane(key,axis)));
    }

    internal void ToggleColor(int index,string key,JsonArray vector)
    {
        bool remove=Enumerable.Range(0,vector.Count).All(i=>EffectIcon(index,key,i)=="◆");
        Edit(ls=>{
            for(int i=0;i<vector.Count;i++)
                if (remove || EffectIcon(index,key,i)!="◆")
                    WriteFx(ls[Index]!["effects"]![index]!,key,Scalar(vector[i]),i,vector,true);
        });
        ChannelIndex=Array.FindIndex(AllSpecs,s=>s.Id==Fx(index,Lane(key,0)));
    }
}

public sealed partial class EffectsView
{
    void ToggleEffectInput(object? sender,RoutedEventArgs e)
    {
        if (sender is Button { Tag: EffectInput input })
            Change(()=>vm.ToggleEffect(input.Effect,input.Key,double.Parse(input.Value,CultureInfo.InvariantCulture),
                input.Component,input.Vector,input.Choice));
    }

    Button EffectKeyButton(int index,string key,Action toggle,bool color=false)
    {
        var b=new Button {Content=vm.EffectIcon(index,key,color?0:-1),Padding=new Avalonia.Thickness(4,0)};
        ToolTip.SetTip(b,L.T("Add or remove a key at the playhead"));
        b.Click+=(_,_)=>Change(toggle);
        return b;
    }
}
