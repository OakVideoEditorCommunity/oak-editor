using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public static class AssistantEnvironment
{
    private const int Utf8Limit = 96 * 1024;
    private static readonly JsonSerializerOptions WireJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Prepare bounded project and tool context for the system prompt from the current editor
    /// state.</summary>
    public static string Describe(ProjectDocument project, Quercus.Sequence? active, long playhead, AssistantGrants grants)
    {
        bool autonomous = grants.HasFlag(AssistantGrants.Autonomous);
        bool projectGranted = autonomous || grants.HasFlag(AssistantGrants.Project);
        bool mediaGranted = autonomous || grants.HasFlag(AssistantGrants.Media);
        bool nodesGranted = autonomous || grants.HasFlag(AssistantGrants.Nodes);
        if (!projectGranted && !mediaGranted && !nodesGranted) return "{}";
        ArgumentNullException.ThrowIfNull(project);

        var root = new JsonObject();
        JsonArray? otherSequences = null, mediaItems = null, trackItems = null;
        IReadOnlyList<(string Id, string Label, string Category)>? effectTypes = null;
        if (projectGranted)
        {
            var sequences = project.Sequences;
            var projectInfo = new JsonObject
            {
                ["name"] = project.ProjectName,
                ["sequence_count"] = sequences.Count
            };
            otherSequences = new JsonArray();
            foreach (var sequence in sequences)
            {
                if (active?.Id == sequence.Id) continue;
                otherSequences.Add((JsonNode)DescribeSequence(sequence, project.Length(sequence.Id)));
            }
            if (active is Sequence current)
            {
                var activeInfo = DescribeSequence(current, project.Length(current.Id));
                var head = new JsonObject { ["frame"] = playhead };
                if (current.FrameRate.Numerator > 0 && current.FrameRate.Denominator > 0)
                    head["seconds"] = Math.Round(playhead * (double)current.FrameRate.Denominator /
                        current.FrameRate.Numerator, 6, MidpointRounding.AwayFromZero);
                activeInfo["playhead"] = head;
                trackItems = new JsonArray();
                foreach (var track in project.Tracks(current.Id))
                {
                    trackItems.Add((JsonNode)new JsonObject
                    {
                        ["id"] = Id(track.Id),
                        ["kind"] = track.Media.ToString().ToLowerInvariant(),
                        ["index"] = track.Index,
                        ["clips"] = track.Blocks.Count(block => block.IsClip),
                        ["transitions"] = track.Blocks.Count(block => block.Transition != null),
                        ["locked"] = track.Locked,
                        ["muted"] = track.Muted,
                        ["solo"] = track.Solo
                    });
                }
                activeInfo["tracks"] = trackItems;
                projectInfo["active_sequence"] = activeInfo;
            }
            else projectInfo["active_sequence"] = null;
            projectInfo["other_sequences"] = otherSequences;
            root["project"] = projectInfo;
        }
        if (mediaGranted)
        {
            var sources = project.Sources;
            mediaItems = new JsonArray();
            foreach (var source in sources)
                mediaItems.Add((JsonNode)new JsonObject
                {
                    ["id"] = Id(source.Id), ["name"] = MediaName(source.Path)
                });
            root["media"] = new JsonObject { ["count"] = sources.Count, ["items"] = mediaItems };
        }
        if (nodesGranted)
        {
            effectTypes = EditorSession.NodeTypes();
            root["effects"] = DescribeEffects(effectTypes, effectTypes.Count);
        }
        if (Fits(root)) return Serialize(root);

        root["truncated"] = true;
        var omitted = new JsonObject();
        root["omitted"] = omitted;
        if (otherSequences is { Count: > 0 })
        {
            omitted["sequences"] = otherSequences.Count;
            otherSequences.Clear();
        }
        if (!Fits(root) && mediaItems is { Count: > 0 })
        {
            omitted["media_items"] = mediaItems.Count;
            mediaItems.Clear();
        }
        if (!Fits(root) && trackItems is { Count: > 0 })
        {
            omitted["tracks"] = trackItems.Count;
            trackItems.Clear();
        }
        if (!Fits(root) && effectTypes != null)
        {
            int low = 0, high = effectTypes.Count, keep = 0;
            while (low <= high)
            {
                int count = low + (high - low) / 2;
                root["effects"] = DescribeEffects(effectTypes, count);
                omitted["effects"] = effectTypes.Count - count;
                if (Fits(root))
                {
                    keep = count;
                    low = count + 1;
                }
                else high = count - 1;
            }
            root["effects"] = DescribeEffects(effectTypes, keep);
            omitted["effects"] = effectTypes.Count - keep;
        }
        return Fits(root) ? Serialize(root) :
            """{"truncated":true,"note":"Environment omitted to fit the 96KiB UTF-8 budget."}""";
    }

    /// <summary>Describe sequence geometry and timing without losing fractional frame rates.</summary>
    private static JsonObject DescribeSequence(Sequence sequence, Rational duration) => new()
    {
        ["id"] = Id(sequence.Id),
        ["name"] = sequence.Name,
        ["width"] = sequence.Width,
        ["height"] = sequence.Height,
        ["frame_rate"] = Time(sequence.FrameRate),
        ["duration"] = Time(duration)
    };

    /// <summary>Expose effect identifiers alongside display names for tool selection.</summary>
    private static JsonObject DescribeEffects(IReadOnlyList<(string Id, string Label, string Category)> types, int count)
    {
        var categories = new JsonArray();
        var groups = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        foreach (var type in types.Take(count))
        {
            if (!groups.TryGetValue(type.Category, out var items))
            {
                items = new JsonArray();
                groups.Add(type.Category, items);
                categories.Add((JsonNode)new JsonObject { ["name"] = type.Category, ["effects"] = items });
            }
            items.Add((JsonNode)new JsonObject { ["id"] = type.Id, ["name"] = type.Label });
        }
        return new JsonObject { ["count"] = types.Count, ["categories"] = categories };
    }

    /// <summary>Encode rational time as two integers for exact reconstruction.</summary>
    private static JsonObject Time(Rational value) => new()
    {
        ["num"] = value.Numerator, ["den"] = value.Denominator
    };

    /// <summary>Preserve full-width node IDs across JSON clients with limited numeric precision.</summary>
    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Strip either platform’s directory separator when only a media label is needed.</summary>
    private static string MediaName(string path)
    {
        int separator = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return separator < 0 ? path : path[(separator + 1)..];
    }

    /// <summary>Check the encoded byte budget after adding optional context.</summary>
    private static bool Fits(JsonObject root) => Encoding.UTF8.GetByteCount(Serialize(root)) <= Utf8Limit;

    /// <summary>Use the same JSON representation for budgeting and delivery.</summary>
    private static string Serialize(JsonObject root) => root.ToJsonString(WireJson);
}
