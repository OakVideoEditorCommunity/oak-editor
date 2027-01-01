using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace OakEffects;

public sealed partial class Editor
{
    readonly Dictionary<string,IReadOnlyList<EffectParameter>> schemas = new();

    internal static string InputLabel(string type, string key, string fallback) =>
        type == "org.olivevideoeditor.Olive.ramp" ? key switch
        {
            "point0_in" => L.T("Ramp start"),
            "point1_in" => L.T("Ramp end"),
            "color0_in" => L.T("Ramp start color"),
            "color1_in" => L.T("Ramp end color"),
            _ => Labels.ParameterName(type,key,fallback)
        } : Labels.ParameterName(type,key,string.IsNullOrEmpty(fallback) ? key : fallback);

    // Read implicit defaults without materialising them in the project until edited.
    EffectRow Describe(JsonNode effect, int index)
    {
        string type = effect["type_id"]!.ToString();
        const string prefix = "org.olivevideoeditor.Olive.";
        string id = type.StartsWith(prefix,StringComparison.Ordinal) ? type[prefix.Length..] : type;
        bool transform = type == prefix+"transform";
        bool custom = id is "camera" or "light" or "tint" or "posterize" or "vignette" or "perspective" or "particles";
        if (!schemas.TryGetValue(type,out var schema))
        {
            schema = [];
            if (!transform && !custom && type.StartsWith(prefix,StringComparison.Ordinal) &&
                Builtins.Any(n => n.Equals(id,StringComparison.OrdinalIgnoreCase)))
            {
                try { schema = EditorSession.BuiltinParameters(type); }
                catch (EntryPointNotFoundException) { /* Legacy engine: use stored fields. */ }
            }
            schemas[type] = schema;
        }
        var scalars = effect["params"]?.AsObject();
        var vectors = effect["vectors"]?.DeepClone().AsObject() ?? new JsonObject();
        string? mode = type == "org.olivevideoeditor.Olive.ramp" ? scalars?["ramp_mode_in"]?.ToString() : null;
        string Label(string key, string fallback)
        {
            string label = InputLabel(type,key,fallback);
            return mode is "1" or "2" ? Labels.RadialLabel(key,label) : label;
        }
        var inputs = new List<EffectInput>();
        var colors = new Dictionary<string,string>();
        var known = new HashSet<string>();
        foreach (var field in schema)
        {
            string key = field.Id;
            if (field.Element >= 0 || field.Kind is ParameterKind.Text or ParameterKind.Rational or ParameterKind.Button ||
                !known.Add(key)) continue;
            if (id=="ramp" && RampStops.IsSlot(key)) continue;
            string label = Label(key,field.Label);
            if (field.Kind is ParameterKind.Vector2 or ParameterKind.Vector3 or ParameterKind.Vector4 or ParameterKind.Color)
            {
                if (vectors[key] == null)
                    vectors[key] = new JsonArray(field.Value.Split(' ').Select(v => (JsonNode)double.Parse(v,CultureInfo.InvariantCulture)).ToArray());
                if (field.Kind == ParameterKind.Color) colors[key] = label;
            }
            else
                inputs.Add(new(index,key,scalars?[key]?.ToString() ?? field.Value)
                    { Caption=label, CanPick=transform && key is "x" or "anchor_x", Options=(id,key) switch
                        {
                            ("ramp","ramp_mode_in") => Labels.RampOptions,
                            ("ramp","ramp_curve_in") => Labels.RampCurves,
                            _ => field.Kind == ParameterKind.Boolean ? [L.T("Off"),L.T("On")] : field.Options
                        } });
        }
        if (scalars != null)
            foreach (var (key,value) in scalars)
                if (!known.Contains(key)) inputs.Add(new(index,key,value!.ToString(),transform) { Caption=custom ? L.T(key) : null });
        foreach (var (key,node) in vectors)
        {
            if (node is not JsonArray data || (id=="ramp" && RampStops.IsSlot(key))) continue;
            if (colors.ContainsKey(key) || (!known.Contains(key) && EffectsView.IsColorVector(key,data)))
            {
                colors.TryAdd(key,key=="color_key" ? L.T("Key color") : key);
                continue;
            }
            var label = Label(key,schema.FirstOrDefault(f=>f.Id==key)?.Label ?? key);
            for (int axis=0;axis<data.Count;axis++)
                inputs.Add(new(index,key,data[axis]!.ToString())
                {
                    Caption=label+" "+(axis<4 ? "XYZW"[axis].ToString() : axis.ToString()),
                    CanPick=axis==0 && data.Count==2 && Workspace.HasPositionAxes(type,key),
                    Component=axis, Vector=data
                });
        }
        List<RampStops.Stop>? stops=null;
        if (id=="ramp" && known.Contains(RampStops.Position(0)))
        {
            Oak.Application.RgbaColor Read(string key)
            {
                if (vectors[key] is not JsonArray a) return new(1,1,1,1);
                double Channel(int n)=>double.Parse(a[n]!.ToString(),CultureInfo.InvariantCulture);
                return new(Channel(0),Channel(1),Channel(2),Channel(3));
            }
            stops=[new(-1,0,Read("color0_in")),new(-2,1,Read("color1_in"))];
            for (int i=0;i<RampStops.Count;i++)
                if (double.TryParse(scalars?[RampStops.Position(i)]?.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double at) && at>0 && at<1)
                    stops.Add(new(i,at,Read(RampStops.ColorKey(i))));
        }
        if (mode == "2") colors.Remove("color1_in");
        return new(index,id is "camera" or "light" ? L.T(id=="camera" ? "Camera" : "Point light") : EffectName(Effects.FirstOrDefault(name=>name.Equals(id,StringComparison.OrdinalIgnoreCase)) ?? id),
            effect["enabled"]?.GetValue<bool>() ?? true,inputs.ToArray(),vectors,colors) { Stops=stops, RampMode=mode=="2" ? 2 : mode=="1" ? 1 : 0 };
    }
}
