using System.Text;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class AutonomousTools
{
    // Like the effects inspector these are scoped to node access. No path,
    // executable expression, plug-in id or arbitrary composition import.
    private void RegisterCompositions()
    {
        if (!nodes) return;
        const string scene = """{"type":"integer","minimum":0,"maximum":4095}""";
        const string layer = """{"type":"string","maxLength":20,"minLength":1}""";
        const string text = """{"type":"string","minLength":1,"maxLength":2048}""";
        static JsonObject Read(string data) => data.Length == 0
            ? new JsonObject {["Version"]=1,["Scenes"]=new JsonArray(),["Selected"]=0,["Frame"]=0,["Quality"]=0,
                ["Media"]=new JsonObject(),["Report"]=""}
            : ProjectDocument.ReadEffects(data);
        static JsonArray Layers(JsonNode item) => item["Document"]!["root"]!["layers"]!.AsArray();
        void Add(string name,string description,string fields,string required,bool writes,
            Func<JsonObject,JsonArray,JsonObject,JsonObject> run)
        {
            var schema="{\"type\":\"object\",\"properties\":{"+fields+"},\"required\":["+required+"],\"additionalProperties\":false}";
            Register(name,description,schema,writes,args=>
            {
                var expected=document.EffectsSnapshot;
                var data=Read(expected);
                var scenes=data["Scenes"]!.AsArray();
                var result=run(args,scenes,data);
                if (writes)
                {
                    int index=args.ContainsKey("scene")?(int)Number(args["scene"]!):scenes.Count-1;
                    using var check=Composition.Load(Encoding.UTF8.GetBytes(scenes[index]!["Document"]!.ToJsonString()));
                    document.EditEffects(expected,data.ToJsonString());
                }
                return result;
            });
        }
        Add("composition_list","List Oak Effects compositions with zero-based scene indices and layer counts.","","",false,(_,scenes,_)=>{
            var items=new JsonArray();
            for(int i=0;i<scenes.Count;i++)
                items.Add((JsonNode)new JsonObject{["scene"]=i,["layers"]=Layers(scenes[i]!).Count,["fps"]=scenes[i]!["Fps"]!.DeepClone()});
            return new JsonObject{["scenes"]=items};
        });
        Register("composition_create", "Create an empty Oak Effects scene matching the sequence format.",
            """{"type":"object","properties":{"name":{"type":"string","minLength":1,"maxLength":2048},"seconds":{"type":"number","minimum":0.1,"maximum":86400}},"required":["name","seconds"],"additionalProperties":false}""",
            true, args => new JsonObject { ["scene"] = document.CreateComposition(args["name"]!.GetValue<string>(),
                sequence.Width, sequence.Height, Number(args["seconds"]!), (double)sequence.FrameRate.Numerator / sequence.FrameRate.Denominator) });
        if (media) Register("composition_from_clip", "Create an editable composition from a footage clip, preserving its source clock and leaving the clip in place.",
            """{"type":"object","properties":{"clip":{"type":"string"}},"required":["clip"],"additionalProperties":false}""",
            true, args => new JsonObject { ["scene"] = document.CreateClipComposition(sequence,Id(args,"clip")) });
        Register("composition_link_clip", "Link a composition on a new video track at a sequence frame without rendering.",
            """{"type":"object","properties":{"scene":{"type":"integer","minimum":0,"maximum":4095},"start":{"type":"integer","minimum":0,"maximum":2147483647}},"required":["scene","start"],"additionalProperties":false}""",
            true, args =>
            {
                var snapshot = document.EffectsSnapshot;
                var project = Read(snapshot);
                var item = project["Scenes"]![(int)Number(args["scene"]!)]!;
                if (item["Id"] == null)
                {
                    item["Id"] = Guid.NewGuid().ToString("N");
                    document.EditEffects(snapshot, project.ToJsonString());
                }
                var start = checked((long)Number(args["start"]!));
                document.PlaceComposition(sequence, start, item["Id"]!.GetValue<string>());
                return new JsonObject { ["start"] = start };
            });
        Add("composition_layers","List layer IDs and source kinds. No file paths or content.","\"scene\":"+scene,"\"scene\"",false,(a,scenes,_)=>{
            var items=new JsonArray();
            foreach(var l in Layers(scenes[(int)Number(a["scene"]!)]!))
                items.Add((JsonNode)new JsonObject{["layer"]=l!["id"]!.ToString(),["kind"]=l["source"] is JsonObject o ? o.First().Key : "other",["enabled"]=l["enabled"]?.DeepClone()??true});
            return new JsonObject{["layers"]=items};
        });
        Add("composition_effects","Inspect effect parameters and image ports on a layer without opening plugins.",
            "\"scene\":"+scene+",\"layer\":"+layer,"\"scene\",\"layer\"",false,(a,scenes,_)=>{
            var source=Layers(scenes[(int)Number(a["scene"]!)]!).Single(l=>l!["id"]!.ToString()==a["layer"]!.ToString())!;
            var items=new JsonArray();
            foreach (var fx in source["effects"]?.AsArray() ?? [])
                items.Add((JsonNode)CompositionDescriptor.Read(fx!["type_id"]!.ToString()).Describe(fx));
            return new JsonObject { ["effects"]=items };
        });
        Add("composition_add_text","Add an editable text layer to an Oak Effects scene.","\"scene\":"+scene+",\"text\":"+text,"\"scene\",\"text\"",true,(a,scenes,_)=>{
            var item=scenes[(int)Number(a["scene"]!)]!;
            var layers=Layers(item);
            var id=checked(layers.Select(l=>l!["id"]!.GetValue<ulong>()).DefaultIfEmpty().Max()+1);
            var size=item["Document"]!["root"]!["size"]!;
            var style=new JsonObject{["text"]=a["text"]!.DeepClone(),["points"]=Math.Clamp(size[1]!.GetValue<int>()/12,1,512),
                ["size"]=size.DeepClone(),["rgba"]=new JsonArray(255,255,255,255)};
            layers.Add((JsonNode)new JsonObject{["id"]=id,["name"]="Text",["source"]=new JsonObject{["text"]=style}});
            return new JsonObject{["layer"]=id.ToString(System.Globalization.CultureInfo.InvariantCulture)};
        });
        Add("composition_set_text","Change only the text of a text layer.","\"scene\":"+scene+",\"layer\":"+layer+",\"text\":"+text,"\"scene\",\"layer\",\"text\"",true,(a,scenes,_)=>{
            var target=Layers(scenes[(int)Number(a["scene"]!)]!).Single(l=>l!["id"]!.GetValue<ulong>()==Id(a,"layer"));
            if(target!["source"] is not JsonObject src || src["text"] is not JsonObject style)throw new InvalidOperationException("Not text");
            style["text"]=a["text"]!.DeepClone();
            return new JsonObject{["ok"]=true};
        });
    }
}
