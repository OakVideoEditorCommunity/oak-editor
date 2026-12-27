namespace Oak.Application;

public static class EffectLabels
{
    /// <summary>Resolve an effect title while retaining the supplied name for unknown types.</summary>
    public static string Name(LanguagePacks? packs, string typeId, string fallback) =>
        packs?.Get($"node.{typeId.Split('.').Last()}.name", fallback) ?? fallback;

    /// <summary>Translate an input within its effect’s namespace so shared IDs can have distinct
    /// labels.</summary>
    public static string Parameter(LanguagePacks? packs, string typeId, string parameterId, string fallback) =>
        packs?.Get($"node.{typeId.Split('.').Last()}.input.{parameterId}", fallback) ?? fallback;
}
