using System.Text.Json.Nodes;

namespace Quercus;

// Inspecting a saved node must never instantiate an untrusted OFX binary.
// Plug-in parameters come from the instance snapshot captured at insertion.
public sealed record CompositionDescriptor(string Type, IReadOnlyList<string> Inputs,
    IReadOnlyList<EffectParameter> Parameters)
{
    public static CompositionDescriptor Read(string type)
    {
        string[] ports = Composition.EffectInputs(type) is {} data
            ? JsonNode.Parse(data)!.AsArray().Select(x=>x!.GetValue<string>()).ToArray() : [];
        const string prefix = "org.olivevideoeditor.Olive.";
        IReadOnlyList<EffectParameter> schema = [];
        if (type.StartsWith(prefix,StringComparison.Ordinal) &&
            type[prefix.Length..] is not ("transform" or "camera" or "light" or "tint" or
                "posterize" or "vignette" or "perspective" or "particles"))
            schema = EditorSession.BuiltinParameters(type);
        return new(type,ports,schema);
    }

    public JsonObject Describe(JsonNode instance)
    {
        var parameters = new JsonObject();
        foreach (var field in Parameters)
            if (field.Element < 0 && field.Kind is not (ParameterKind.Text or ParameterKind.Button or ParameterKind.Rational))
                parameters[field.Id] = new JsonObject { ["kind"]=field.Kind.ToString(),
                    ["default"]=field.Value, ["animatable"]=field.Animatable };
        foreach (var group in new[] { "params","vectors" })
            if (instance[group] is JsonObject fields)
                foreach (var (id,_) in fields)
                    parameters[id] ??= new JsonObject { ["kind"]=instance["param_types"]?[id]?.ToString()
                        ?? (group=="vectors" ? "vector" : "float") };
        return new JsonObject { ["type"]=Type, ["inputs"]=new JsonArray(Inputs.Select(s=>(JsonNode)s).ToArray()),
            ["parameters"]=parameters };
    }
}
