using System.Globalization;
using System.Text.Json.Nodes;
using System.Text;

namespace OakEffects;

// Parse into Quercus' expression document. Evaluation stays in the compositor.
internal sealed class Formula(string text)
{
    int pos, depth;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    void Skip()
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            pos++;
    }
    FormatException Error() => new(L.Format("Invalid formula at character {0}", pos + 1));
    bool Take(char c)
    {
        Skip();
        if (pos == text.Length || text[pos] != c)
            return false;
        pos++;
        return true;
    }
    void Expect(char c)
    {
        if (!Take(c))
            throw Error();
    }
    string Word()
    {
        Skip();
        int start = pos;
        while (pos < text.Length && (char.IsAsciiLetterOrDigit(text[pos]) || text[pos] == '_'))
            pos++;
        if (pos == start)
            throw Error();
        return text[start..pos];
    }
    double Number()
    {
        Skip();
        int start = pos;
        if (pos < text.Length && text[pos] is '-' or '+')
            pos++;
        while (pos < text.Length && (char.IsAsciiDigit(text[pos]) || text[pos] == '.'))
            pos++;
        if (pos < text.Length && text[pos] is 'E' or 'e')
        {
            pos++;
            if (pos < text.Length && text[pos] is '-' or '+')
                pos++;
            while (pos < text.Length && char.IsAsciiDigit(text[pos]))
                pos++;
        }
        if (!double.TryParse(text[start..pos], NumberStyles.Float, Inv, out var x) || !double.IsFinite(x))
            throw Error();
        return x;
    }
    static JsonNode Const(double n) => new JsonObject { ["constant"] = n };
    static JsonNode Pair(string op, JsonNode a, JsonNode b) => new JsonObject { [op] = new JsonArray(a, b) };
    JsonNode Atom()
    {
        if (++depth > 24)
            throw Error();
        var result = Primary();
        depth--;
        return result;
    }
    JsonNode Primary()
    {
        if (Take('('))
        {
            var sub = Sum();
            Expect(')');
            return sub;
        }
        Skip();
        if (pos == text.Length)
            throw Error();
        if (text[pos] == '-' && (pos + 1 == text.Length || !char.IsAsciiDigit(text[pos + 1]) && text[pos + 1] != '.'))
        {
            pos++;
            return Pair("mul", Const(-1), Atom());
        }
        if (!char.IsAsciiLetter(text[pos]))
            return Const(Number());
        string id = Word();
        if (id is "time" or "value")
            return JsonValue.Create(id)!;
        Expect('(');
        JsonNode node;
        if (id == "property")
        {
            if (!ulong.TryParse(Word(), out var layer))
                throw Error();
            Expect(',');
            string name = Word();
            if (!Editor.Specs.Any(p => p.Id == name && name != "source_time"))
                throw Error();
            node = new JsonObject { [id] = new JsonArray(layer, name) };
        }
        else if (id == "loop")
            node = new JsonObject { [id] = Number() };
        else if (id is "sin" or "cos")
            node = new JsonObject { [id] = Sum() };
        else
            throw Error();
        Expect(')');
        return node;
    }
    JsonNode Product()
    {
        var a = Atom();
        while (Take('*'))
            a = Pair("mul", a, Atom());
        return a;
    }
    JsonNode Sum()
    {
        var a = Product();
        while (true)
        {
            if (Take('+'))
                a = Pair("add", a, Product());
            else if (Take('-'))
                a = Pair("add", a, Pair("mul", Const(-1), Product()));
            else
                return a;
        }
    }
    internal JsonNode Parse()
    {
        if (text.Length > 4096)
            throw Error();
        var result = Sum();
        Skip();
        if (pos != text.Length)
            throw Error();
        result.ToJsonString(); // reject structures deeper than the document writer allows
        return result;
    }
    internal static string Print(JsonNode node)
    {
        if (node is not JsonObject obj)
            return node.ToString();
        var (op, v) = obj.First();
        return op switch
        {
            "add" or "mul" => $"({Print(v![0]!)} {(op == "add" ? "+" : "*")} {Print(v[1]!)})",
            "property" => $"property({v![0]}, {v[1]})",
            "constant" => v!.ToJsonString(),
            "loop" => $"loop({v})",
            _ => $"{op}({Print(v!)})"
        };
    }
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
        var copy = JsonNode.Parse(Json)!;
        var l = copy["root"]!["layers"]![Index]!;
        (l["expressions"] ??= new JsonObject())[ActiveId] = expression.DeepClone();
        using var preview = Quercus.Composition.Load(Encoding.UTF8.GetBytes(copy.ToJsonString()));
        var (n, d) = Time(Frame / Fps);
        return JsonNode.Parse(preview.Properties(n, d))![Index]![ActiveId]!.GetValue<double>().ToString("G8", CultureInfo.InvariantCulture);
    }
}
