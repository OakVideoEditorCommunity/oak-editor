using Avalonia;
using Oak.Application;
namespace OakEffects;
internal static class L
{
    static readonly LanguagePacks Packs = new([], Labels.Packs?.Active ?? "en-US", "Oak.fx.");
    static readonly Dictionary<string,string> Keys = Packs.EnglishEntries.ToDictionary(k=>k.Value,k=>k.Key);
    public static void Initialize(Application app)
    {
        Packs.Select(Labels.Packs?.Active ?? "en-US");
        foreach(var pair in Keys) app.Resources[pair.Value]=Packs.Get(pair.Value,pair.Key);
    }
    public static string T(string english) => Keys.TryGetValue(english, out var key) ? Packs.Get(key, english) : english;
    public static string Format(string english, params object[] args)
    {
        try
        {
            return string.Format(T(english), args);
        }
        catch (FormatException) { return string.Format(english, args); }
    }
}
public sealed partial class Editor
{
    public string[] EffectNames => Effects.Select(EffectName).ToArray();
}
