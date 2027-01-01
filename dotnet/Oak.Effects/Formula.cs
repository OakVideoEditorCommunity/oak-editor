using System.Globalization;
using System.Text.Json.Nodes;
using System.Text;

namespace OakEffects;

// Parse into Quercus' expression document. Evaluation stays in the compositor.
internal sealed class Formula(string text, Editor? editor = null, bool selector = false)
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
        if (selector)
        {
            if (id is "textIndex" or "textTotal" or "selectorValue")
                return JsonValue.Create(id switch { "textIndex"=>"text_index", "textTotal"=>"text_total", _=>"selector_value" })!;
            if (id is "property" or "loop" or "loopOut" or "valueAtTime") throw Error();
        }
        if (id == "index" && editor != null) return Const(editor.Selection + 1);
        if (id == "Math")
        {
            Expect('.');
            id = Word();
            if (id == "PI") return Const(Math.PI);
            if (id is not ("sin" or "cos")) throw Error();
        }
        if (id == "thisComp" && editor != null)
        {
            Expect('.');
            if (Word() != "layer") throw Error();
            Expect('(');
            Skip();
            if (pos >= text.Length || text[pos] is not ('"' or (char)39)) throw Error();
            char quote = text[pos++];
            int end = text.IndexOf(quote, pos);
            if (end < 0) throw Error();
            string name = text[pos..end];
            var layer = editor.Layers.Reverse().FirstOrDefault(l => l?["name"]?.ToString() == name);
            if (layer == null) throw Error();
            pos = end + 1;
            Expect(')');
            Expect('.');
            string attr = Word();
            if (attr == "transform") { Expect('.'); attr = Word(); }
            if (attr is "position" or "scale" or "anchorPoint")
            {
                string axis = editor.ActiveId.EndsWith("y", StringComparison.Ordinal) ? "y" : "x";
                if (Take('['))
                {
                    axis = Word() switch { "0" => "x", "1" => "y", _ => throw Error() };
                    Expect(']');
                }
                attr = (attr switch { "scale" => "scale_", "anchorPoint" => "anchor_", _ => "" }) + axis;
            }
            else if (attr is not ("rotation" or "opacity")) throw Error();
            return new JsonObject { ["property"] = new JsonArray(layer["id"]!.DeepClone(), attr) };
        }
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
        else if (id == "random")
        {
            double lo=0, hi=1;
            if (!Take(')'))
            {
                hi=Number();
                if (Take(',')) (lo,hi)=(hi,Number());
                Expect(')');
            }
            return new JsonObject { ["random"]=new JsonArray(lo,hi) };
        }
        else if (id == "wiggle")
        {
            double frequency = Number();
            Expect(',');
            double amplitude = Number();
            if (frequency is < 0 or > 1e6 || Math.Abs(amplitude) > 1e9)
                throw Error();
            node = new JsonObject { [id] = new JsonArray(frequency, amplitude) };
        }
        else if (id == "loopOut")
        {
            Skip();
            string mode = "cycle";
            if (pos < text.Length && text[pos] != ')')
            {
                char quote = text[pos];
                if (quote != '"' && quote != (char)39)
                    throw Error();
                pos++;
                mode = Word();
                Expect(quote);
                if (mode is not ("cycle" or "pingpong" or "offset"))
                    throw Error();
            }
            node = new JsonObject { ["loop_out"] = mode };
        }
        else if (id == "valueAtTime")
            node = new JsonObject { ["value_at_time"] = Sum() };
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
        while (true)
        {
            if (Take('*')) a = Pair("mul", a, Atom());
            else if (Take('/')) a = Pair("div", a, Atom());
            else break;
        }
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
        Skip();
        double? seed=null;
        bool timeless=false;
        if (!selector && text.AsSpan(pos).StartsWith("seedRandom",StringComparison.Ordinal))
        {
            if (Word()!="seedRandom") throw Error();
            Expect('(');
            Skip();
            if (text.AsSpan(pos).StartsWith("index",StringComparison.Ordinal) && editor!=null)
            {
                if (Word() != "index") throw Error();
                seed=editor.Selection+1;
            }
            else seed=Number();
            if(Take(',')) timeless=Word() switch { "true"=>true, "false"=>false, _=>throw Error() };
            Expect(')');
            Expect(';');
        }
        var result = Sum();
        if(seed.HasValue) result=new JsonObject { ["seeded"]=new JsonArray(seed.Value,timeless,result) };
        Take(';');
        Skip();
        if (pos != text.Length)
            throw Error();
        result.ToJsonString(); // reject structures deeper than the document writer allows
        return result;
    }
    internal static string Print(JsonNode node)
    {
        if (node is not JsonObject obj)
            return node.ToString() switch
            {
                "text_index"=>"textIndex", "text_total"=>"textTotal", "selector_value"=>"selectorValue",
                var word => word
            };
        var (op, v) = obj.First();
        return op switch
        {
            "add" or "mul" => $"({Print(v![0]!)} {(op == "add" ? "+" : "*")} {Print(v[1]!)})",
            "random" => $"random({v![0]!.ToJsonString()}, {v[1]!.ToJsonString()})",
            "seeded" => $"seedRandom({v![0]!.ToJsonString()}, {v[1]!.ToJsonString()}); {Print(v[2]!)}",
            "div" => $"({Print(v![0]!)} / {Print(v[1]!)})",
            "value_at_time" => $"valueAtTime({Print(v!)})",
            "loop_out" => $"loopOut({v!.ToJsonString()})",
            "wiggle" => $"wiggle({v![0]!.ToJsonString()}, {v[1]!.ToJsonString()})",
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
