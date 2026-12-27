using System.Globalization;
using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

// Runs on the editor thread. The broker authenticates the negotiated capability
// before forwarding a request. Do not put source paths into timeline responses.
public sealed partial class ProjectDocument
{
    /// <summary>Serialize native identifiers losslessly for extension clients.</summary>
    private static string Key(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Retain exact numerator and denominator across the JSON boundary.</summary>
    private static JsonObject Time(Rational time) => new()
    {
        ["num"] = time.Denominator > 0 ? time.Numerator : 0, ["den"] = Math.Max(1, time.Denominator)
    };

    /// <summary>Describe sequence identity and format without enumerating timeline blocks.</summary>
    private JsonObject Describe(Sequence seq) => new()
    {
        ["id"] = Key(seq.Id), ["name"] = seq.Name,
        ["fps"] = Time(seq.FrameRate), ["duration"] = Time(Length(seq.Id)),
        ["width"] = seq.Width, ["height"] = seq.Height
    };

    /// <summary>Enumerate project sequences for the extension handshake.</summary>
    private JsonObject ProjectInfo()
    {
        var sequences = new JsonArray();
        foreach (var seq in Sequences) sequences.Add((JsonNode)Describe(seq));
        return new JsonObject
        {
            ["name"] = session.ProjectName, ["path"] = null,
            ["modified"] = dirty, ["sequences"] = sequences
        };
    }

    /// <summary>Return the source inventory used to resolve later extension requests.</summary>
    private JsonObject MediaList()
    {
        var items = new JsonArray();
        foreach (var source in Sources)
            items.Add((JsonNode)new JsonObject
            {
                ["id"] = Key(source.Id), ["name"] = Path.GetFileName(source.Path),
                ["path"] = source.Path, ["duration"] = Time(source.Length)
            });
        return new JsonObject { ["footage"] = items };
    }

    /// <summary>Expand the selected sequence with its timeline structure.</summary>
    private JsonObject Structure(Sequence seq)
    {
        var description = Describe(seq);
        var tracks = new JsonArray();
        foreach (var track in Tracks(seq.Id))
        {
            var clips = new JsonArray();
            foreach (var block in track.Blocks.Where(b => b.IsClip))
            {
                var clip = new JsonObject
                {
                    ["id"] = Key(block.Id), ["name"] = block.Name, ["enabled"] = block.Enabled,
                    ["in"] = Time(block.Start), ["out"] = Time(block.End), ["media_in"] = Time(block.MediaIn)
                };
                if (block.FootageId is ulong id) clip["footage"] = Key(id);
                clips.Add((JsonNode)clip);
            }
            tracks.Add((JsonNode)new JsonObject
            {
                ["id"] = Key(track.Id), ["type"] = track.Media.ToString().ToLowerInvariant(),
                ["index"] = track.Index, ["clips"] = clips
            });
        }
        description["tracks"] = tracks;
        return new JsonObject { ["sequence"] = description };
    }

    /// <summary>Answer one extension protocol line in the context of the open document.</summary>
    public string AnswerExtension(string line)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var request = JsonNode.Parse(line)!.AsObject();
        var result = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone() };
        // Keep error code and optional entity identity in the protocol response.
        string Error(int code, string message, string? entity = null)
        {
            result.Remove("result");
            result["error"] = new JsonObject { ["code"] = code, ["message"] = message };
            if (entity != null) result["error"]!["data"] = new JsonObject { ["entity"] = entity };
            return result.ToJsonString();
        }
        switch (request["method"]!.GetValue<string>())
        {
            case "project.get_info": result["result"] = ProjectInfo(); break;
            case "media.list_footage": result["result"] = MediaList(); break;
            case "timeline.get_structure":
                if (request["params"] is not JsonObject args || args["sequence"] is not JsonValue key ||
                    !key.TryGetValue<string>(out var requested))
                    return Error(-32602, "Missing sequence id");
                var sequence = Sequences.Where(s => Key(s.Id) == requested).Cast<Sequence?>().SingleOrDefault();
                if (sequence is not Sequence seq) return Error(-32003, "Unknown sequence", requested);
                result["result"] = Structure(seq);
                break;
            default: return Error(-32601, "Unknown read method");
        }
        string response = result.ToJsonString();
        return System.Text.Encoding.UTF8.GetByteCount(response) > 16 * 1024 * 1024
            ? Error(-32007, "Response too large") : response;
    }
}
