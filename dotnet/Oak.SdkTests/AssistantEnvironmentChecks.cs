using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Oak.Application;
using Quercus;

internal static class AssistantEnvironmentChecks
{
    /// <summary>Verify assistant environment metadata against session capabilities.</summary>
    public static void Run(string root, string fixture)
    {
        using var document = new ProjectDocument(EditorSession.Create(), root);
        document.RenameCopy("Environment 🎬");
        ulong activeId = document.Create(new Sequence(0, "Active sequence", 1920, 1080, new Rational(30, 1)));
        var active = document.Sequences.Single(sequence => sequence.Id == activeId);
        document.PlaceTitle(activeId, null, 0, 60, "Intro");
        document.AddTrack(activeId, TrackMedia.Audio);
        var audio = document.Tracks(activeId).First(track => track.Media == TrackMedia.Audio);
        document.SetTrack(audio.Id, TrackSwitch.Muted, true);
        document.SetTrack(audio.Id, TrackSwitch.Locked, true);
        ulong otherId = document.Create(new Sequence(0, "Other sequence", 1280, 720, new Rational(25, 1)));
        document.Import(Path.GetFullPath(fixture));
        var source = document.Sources.Single();
        long revision = document.Revision, history = EditHistory.Position;

        string empty = AssistantEnvironment.Describe(document, active, 15,
            AssistantGrants.Frame | AssistantGrants.Shots | AssistantGrants.AnyFrame |
            AssistantGrants.Speech | AssistantGrants.Suggest);
        Require(empty == "{}", "Unrelated grants exposed environment data");

        var projectOnly = Read(AssistantEnvironment.Describe(document, active, 15, AssistantGrants.Project));
        Require(projectOnly["media"] == null && projectOnly["effects"] == null,
            "Project grant exposed media or effects");
        var project = projectOnly["project"]!;
        Require(project["name"]!.GetValue<string>() == "Environment 🎬" &&
            project["sequence_count"]!.GetValue<int>() == 2, "Wrong project identity");
        var activeInfo = project["active_sequence"]!;
        Require(activeInfo["id"]!.GetValue<string>() == Key(activeId) &&
            activeInfo["name"]!.GetValue<string>() == active.Name &&
            activeInfo["width"]!.GetValue<int>() == 1920 && activeInfo["height"]!.GetValue<int>() == 1080 &&
            activeInfo["frame_rate"]!["num"]!.GetValue<long>() == 30 &&
            activeInfo["frame_rate"]!["den"]!.GetValue<long>() == 1 &&
            activeInfo["duration"]!["num"]!.GetValue<long>() != 0 &&
            activeInfo["playhead"]!["frame"]!.GetValue<long>() == 15 &&
            activeInfo["playhead"]!["seconds"]!.GetValue<double>() == .5,
            "Wrong active sequence or playhead");
        var tracks = activeInfo["tracks"]!.AsArray();
        Require(tracks.Count == document.Tracks(activeId).Count &&
            tracks.Any(item => item!["id"]!.GetValue<string>() == Key(audio.Id) &&
                item["kind"]!.GetValue<string>() == "audio" && item["locked"]!.GetValue<bool>() &&
                item["muted"]!.GetValue<bool>()), "Track summary omitted track state");
        Require(project["other_sequences"]!.AsArray().Single(item =>
            item!["id"]!.GetValue<string>() == Key(otherId))!["name"]!.GetValue<string>() == "Other sequence",
            "Other sequence summary missing");

        var mediaOnly = Read(AssistantEnvironment.Describe(document, active, 15, AssistantGrants.Media));
        Require(mediaOnly["project"] == null && mediaOnly["effects"] == null,
            "Media grant exposed project or effects");
        var media = mediaOnly["media"]!;
        var item = media["items"]!.AsArray().Single();
        Require(media["count"]!.GetValue<int>() == 1 && item!["id"]!.GetValue<string>() == Key(source.Id) &&
            item["name"]!.GetValue<string>() == Path.GetFileName(source.Path) &&
            !mediaOnly.ToJsonString().Contains(Path.GetDirectoryName(source.Path)!, StringComparison.Ordinal),
            "Media identity wrong or source path exposed");

        var nodesOnly = Read(AssistantEnvironment.Describe(document, active, 15, AssistantGrants.Nodes));
        Require(nodesOnly["project"] == null && nodesOnly["media"] == null,
            "Nodes grant exposed project or media");
        CheckEffects(nodesOnly["effects"]!);

        string autonomousJson = AssistantEnvironment.Describe(document, active, 15, AssistantGrants.Autonomous);
        var autonomous = Read(autonomousJson);
        Require(autonomous["project"] != null && autonomous["media"] != null && autonomous["effects"] != null,
            "Autonomous grant did not include all environment sections");
        Require(!autonomousJson.Contains(Path.GetDirectoryName(source.Path)!, StringComparison.Ordinal),
            "Autonomous environment exposed a source path");
        Require(document.Revision == revision && EditHistory.Position == history &&
            document.Tracks(activeId).Single(track => track.Id == audio.Id).Locked,
            "Environment capture changed revision, history or track locks");

        for (int i = 0; i < 32; i++)
            document.Create(new Sequence(0, $"{i}-{new string('序', 1500)}", 640, 360, new Rational(30, 1)));
        string limitedJson = AssistantEnvironment.Describe(document, active, 15,
            AssistantGrants.Project | AssistantGrants.Nodes);
        var limited = Read(limitedJson);
        Require(Encoding.UTF8.GetByteCount(limitedJson) <= 96 * 1024 &&
            limited["truncated"]!.GetValue<bool>() && limited["omitted"]!["sequences"]!.GetValue<int>() == 33 &&
            limited["project"]!["other_sequences"]!.AsArray().Count == 0,
            "Environment budget or sequence truncation marker wrong");
        CheckEffects(limited["effects"]!);
        Console.WriteLine("ASSISTANT_ENVIRONMENT_OK");
    }

    /// <summary>Compare reported effects with the editable inventory.</summary>
    private static void CheckEffects(JsonNode effects)
    {
        var expected = EditorSession.NodeTypes();
        var actual = effects["categories"]!.AsArray().SelectMany(category => category!["effects"]!.AsArray())
            .Select(effect => effect!).ToArray();
        Require(effects["count"]!.GetValue<int>() == expected.Count && actual.Length == expected.Count &&
            expected.All(type => actual.Any(effect => effect["id"]!.GetValue<string>() == type.Id &&
                effect["name"]!.GetValue<string>() == type.Label)) &&
            actual.All(effect => effect["category"] == null),
            "Effect categories incomplete, including OpenFX");
    }

    /// <summary>Parse the serialized assistant environment.</summary>
    private static JsonObject Read(string json) => JsonNode.Parse(json)!.AsObject();

    /// <summary>Format native IDs as culture-independent JSON keys.</summary>
    private static string Key(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Fail the fixture when required context is missing.</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
