namespace Oak.Application;

public static class EffectLabels
{
    public static string Name(LanguagePacks? packs, string typeId, string fallback) =>
        packs?.Get($"node.{typeId.Split('.').Last()}.name", fallback) ?? fallback;

    public static string Parameter(LanguagePacks? packs, string typeId, string parameterId, string fallback) =>
        packs?.Get($"node.{typeId.Split('.').Last()}.input.{parameterId}", fallback) ?? fallback;
}
