using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace OakEffects;

internal sealed class Formula(string text, Editor? editor = null, bool selector = false)
{
    internal JsonNode Parse()
    {
        try
        {
            return ExpressionService.Parse(text,editor == null ? null :
                new ExpressionContext(editor.Selection, editor.ActiveId, editor.Layers), selector);
        }
        catch (ExpressionError ex)
        {
            throw new FormatException(L.Format("Invalid formula at character {0}", ex.Position),ex);
        }
    }

    internal static string Print(JsonNode node) => ExpressionService.Format(node);
}

public sealed partial class Editor
{
    internal JsonNode? Expression => Selected?["expressions"]?[ActiveId];
    internal void CommitNodes(bool changed, JsonNode? expression, JsonArray? effects) => Edit(ls =>
    {
        var l = ls[Index]!.AsObject();
        if (effects != null)
            l["effects"] = effects.DeepClone();
        if (!changed)
            return;
        if (expression == null)
        {
            l["expressions"]?.AsObject().Remove(ActiveId);
        }
        else
            (l["expressions"] ??= new JsonObject())[ActiveId] = expression.DeepClone();
    });
    internal string[] PropertySources => Layers.Reverse().Select(l => $"{l!["id"]} · {l["name"]}").ToArray();
    internal string EvaluateDraft(JsonNode expression)
    {
        var (n, d) = Time(Frame / Fps);
        return ExpressionService.Evaluate(JsonNode.Parse(Json)!,Index,ActiveId,expression,n,d)
            .ToString("G8", CultureInfo.InvariantCulture);
    }
}
