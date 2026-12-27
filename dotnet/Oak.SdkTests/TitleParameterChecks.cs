using System.Text.Json.Nodes;
using Oak.Application;
using Quercus;

internal static class TitleParameterChecks
{
    private static readonly (string Id, string Value)[] Inputs =
    [
        ("pos_in", "12 -8"),
        ("size_in", "320 120"),
        ("font_family_in", "Sans"),
        ("font_size_in", "36"),
        ("outline_enabled_in", "1"),
        ("outline_color_in", "0.1 0.2 0.3 1"),
        ("outline_width_in", "3"),
        ("glow_enabled_in", "1"),
        ("glow_color_in", "0.4 0.5 0.6 1"),
        ("glow_radius_in", "5"),
        ("color_in", "0.8 0.7 0.6 1"),
        ("auto_size_in", "0"),
        ("halign_in", "2"),
        ("valign_in", "1"),
        ("args_in", "Oak"),
        ("caption_motion_in", "2"),
        ("caption_duration_in", "1.5")
    ];

    /// <summary>Check editable title fields against native metadata.</summary>
    public static void Run(string root)
    {
        Directory.CreateDirectory(root);
        using var document = new ProjectDocument(EditorSession.Create(), root);
        ulong sequence = document.Create(new Sequence(0, "Title parameters", 640, 360, new Rational(30, 1)));
        var tools = new AutonomousTools(document, document.Sequences.Single(), false, false);
        var create = new JsonObject { ["start"] = 0d, ["end"] = 2d, ["text"] = "Intro" };
        foreach (var (id, value) in Inputs) create[id] = value;
        long before = EditHistory.Position;
        string clip = tools.Call("title_add", create)["clip"]!.GetValue<string>();
        if (EditHistory.Position != before + 1) throw new Exception("Title creation was not one undo step");

        var addSchema = tools.OpenAITools().Select(t => t!["function"]!).Single(f => f["name"]!.GetValue<string>() == "title_add");
        foreach (var (id, _) in Inputs)
            if (addSchema["parameters"]!["properties"]![id] == null) throw new Exception($"title_add omitted {id}");

        var fields = tools.Call("title_params", new() { ["clip"] = clip })["params"]!.AsArray();
        // Find a title field by its identifier.
        JsonObject Field(string id)
        {
            int element = id == "args_in" ? 1 : -1;
            var matches = fields.Where(f => f!["input"]!.GetValue<string>() == id &&
                f["element"]!.GetValue<int>() == element).ToArray();
            if (matches.Length != 1) throw new Exception($"Expected one {id}[{element}]: {fields.ToJsonString()}");
            return matches[0]!.AsObject();
        }
        if (Field("plain_text_in")["value"]!.GetValue<string>() != "Intro") throw new Exception("Title text missing");
        foreach (var (id, value) in Inputs)
            if (Field(id)["value"]!.GetValue<string>() != value)
                throw new Exception($"Title parameter {id}: {Field(id)["value"]} instead of {value}");
        if (Field("args_in")["element"]!.GetValue<int>() != 1) throw new Exception("Title argument element");

        tools.Call("title_set_param", new() { ["clip"] = clip, ["input"] = "pos_in", ["value"] = "64 32" });
        tools.Call("title_set_param", new() { ["clip"] = clip, ["input"] = "plain_text_in", ["value"] = "Updated" });
        fields = tools.Call("title_params", new() { ["clip"] = clip })["params"]!.AsArray();
        if (Field("pos_in")["value"]!.GetValue<string>() != "64 32" ||
            Field("plain_text_in")["value"]!.GetValue<string>() != "Updated")
            throw new Exception("Title edits did not persist");

        foreach (string hidden in new[] { "text_in", "caption_design_v1", "use_args_in", "base_in" })
        {
            try
            {
                tools.Call("title_set_param", new() { ["clip"] = clip, ["input"] = hidden, ["value"] = "bad" });
                throw new Exception($"Hidden title input {hidden} was exposed");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Text.Json.JsonException) { }
        }
        Console.WriteLine("TITLE_PARAMETERS_OK");
    }
}
