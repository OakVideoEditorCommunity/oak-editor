using System.Runtime.InteropServices;

namespace Quercus;

public sealed unsafe partial class EditorSession
{
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_instance_create")]
    private static partial ulong OpenInstance(byte* name,nuint size,byte* context,nuint contextSize);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_instance_release")]
    private static partial void ReleaseInstance(ulong instance);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_instance_param_count")]
    private static partial int ParameterCount(ulong instance);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_param_name_at")]
    private static partial int ParameterName(ulong instance,int index,byte* buffer,nuint capacity);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_param_type_at")]
    private static partial int ParameterType(ulong instance,int index,byte* buffer,nuint capacity);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_param_get_double")]
    private static partial int ReadDouble(ulong instance,byte* name,nuint size,double* value,nuint capacity);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_param_get_int")]
    private static partial int ReadInteger(ulong instance,byte* name,nuint size,int* value,nuint capacity);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_param_get_bool")]
    private static partial int ReadBool(ulong instance,byte* name,nuint size);
    [LibraryImport("quercus_engine", EntryPoint = "quercus_ofx_param_get_choice")]
    private static partial int ReadChoice(ulong instance,byte* name,nuint size);

    // Only instantiate the selected descriptor. Discovery is owned by the host.
    public static IReadOnlyList<(string Name,string Kind,double Value)> CompositionParameters(string type)
    {
        if (!OpenFxEnabled || !VideoEffects().Any(f => f.OpenFx && f.Id == type))
            throw new InvalidOperationException("OpenFX: " + type);
        var parts = type.Split(':', 3);
        string? context = parts.Length == 3 && parts[0] == "ofx" ? parts[1] switch
        {
            "retimer" => "OfxImageEffectContextRetimer",
            "paint" => "OfxImageEffectContextPaint",
            "tracker" => "OfxImageEffectContextTracker",
            _ => null
        } : null;
        var id = Utf8.GetBytes(context == null ? type : parts[2]);
        byte[] hint = context == null ? [] : Utf8.GetBytes(context);
        ulong instance;
        fixed (byte* p = id, c = hint)
            instance = OpenInstance(p, (nuint)id.Length, c, (nuint)hint.Length);
        if (instance == 0) throw new InvalidOperationException("OpenFX: " + type);
        try
        {
            var result = new List<(string,string,double)>();
            int count = ParameterCount(instance);
            for (int i=0;i<count;i++)
            {
                string kind = GraphText((p,n) => ParameterType(instance,i,p,n));
                string name = GraphText((p,n) => ParameterName(instance,i,p,n));
                var bytes = Utf8.GetBytes(name);
                nuint length = (nuint)bytes.Length;
                fixed (byte* key=bytes)
                {
                    double d=0;
                    int integer=0;
                    switch (kind)
                    {
                        case "OfxParamTypeDouble" when ReadDouble(instance,key,length,&d,1)==1 && double.IsFinite(d):
                            result.Add((name,"float",d)); break;
                        case "OfxParamTypeInteger" when ReadInteger(instance,key,length,&integer,1)==1:
                            result.Add((name,"int",integer)); break;
                        case "OfxParamTypeBoolean" when ReadBool(instance,key,length) is int flag and >=0:
                            result.Add((name,"bool",flag)); break;
                        case "OfxParamTypeChoice" when ReadChoice(instance,key,length) is int choice and >=0:
                            result.Add((name,"choice",choice)); break;
                    }
                }
            }
            return result;
        }
        finally { ReleaseInstance(instance); }
    }
}
