using System.Text.Json.Nodes;
using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    /// <summary>Create tools bound to this document. Proposals still require the host to apply them explicitly.</summary>
    public ExampleMcpTools CreateExampleMcpTools(Action<EditProposal>? propose = null, bool includePrivateMetadata = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return new ExampleMcpTools(
            (name, args) => ReadExampleMcp(name, args, includePrivateMetadata),
            propose == null ? null : (name, args) =>
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var sequence = CurrentExampleSequence();
                propose(EditProposal.Resolve(sequence, Tracks(sequence.Id), name, args));
            });
    }

    /// <summary>Dispatch an example-MCP query with the caller’s metadata visibility.</summary>
    private JsonObject ReadExampleMcp(string name, JsonObject args, bool includePrivateMetadata)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return name switch
        {
            ExampleMcpTools.ProjectInfo => ExampleProjectInfo(includePrivateMetadata),
            ExampleMcpTools.TimelineGet => ExampleTimeline(args),
            ExampleMcpTools.MediaList => ExampleMedia(includePrivateMetadata),
            ExampleMcpTools.MarkersList => ExampleMarkers(),
            ExampleMcpTools.EffectTypes => ExampleEffectTypes(),
            ExampleMcpTools.History => new JsonObject
            {
                ["can_undo"] = EditHistory.CanUndo, ["can_redo"] = EditHistory.CanRedo,
                ["count"] = EditHistory.Count, ["index"] = EditHistory.Position
            },
            _ => throw new ArgumentException("Unknown tool", nameof(name))
        };
    }

    /// <summary>Require a live sequence for timeline-scoped queries.</summary>
    private Sequence CurrentExampleSequence()
    {
        if (session.CurrentSequence is not ulong id) throw new InvalidOperationException("No active sequence");
        return Sequences.Single(sequence => sequence.Id == id);
    }

    /// <summary>Represent timeline time in the interchange format while handling an absent
    /// denominator.</summary>
    private static JsonObject ExampleTime(Rational time)
    {
        long denominator = Math.Max(1, time.Denominator);
        long numerator = time.Denominator > 0 ? time.Numerator : 0;
        return new JsonObject
        {
            ["num"] = numerator, ["den"] = denominator,
            ["seconds"] = Math.Round(numerator / (double)denominator, 6, MidpointRounding.AwayFromZero)
        };
    }

    /// <summary>Convert a rational timestamp to seconds for numeric tool fields.</summary>
    private static double ExampleSeconds(Rational time) => time.Denominator > 0
        ? Math.Round(time.Numerator / (double)time.Denominator, 6, MidpointRounding.AwayFromZero) : 0;

    /// <summary>Describe the project subject to the current metadata grant.</summary>
    private JsonObject ExampleProjectInfo(bool includePrivateMetadata)
    {
        ulong? current = session.CurrentSequence;
        var sequences = new JsonArray();
        foreach (var sequence in Sequences)
        {
            var tracks = Tracks(sequence.Id);
            sequences.Add((JsonNode)new JsonObject
            {
                ["id"] = Key(sequence.Id), ["name"] = sequence.Name,
                ["width"] = sequence.Width, ["height"] = sequence.Height,
                ["fps"] = ExampleSeconds(sequence.FrameRate),
                ["length_seconds"] = ExampleSeconds(Length(sequence.Id)),
                ["tracks"] = tracks.Count,
                ["clips"] = tracks.Sum(track => track.Blocks.Count(b => b.IsClip)),
                ["current"] = current == sequence.Id
            });
        }
        var result = new JsonObject
        {
            ["name"] = ProjectName, ["revision"] = Revision, ["modified"] = dirty,
            ["current_sequence"] = current is ulong id ? Key(id) : null,
            ["sequences"] = sequences,
            ["markers"] = current is ulong selected ? Markers(selected).Count : 0
        };
        if (includePrivateMetadata)
        {
            result["path"] = SavedPath;
            result["filename"] = SavedPath == null ? null : Path.GetFileName(SavedPath);
        }
        return result;
    }

    /// <summary>Page through imported sources while applying the requested path visibility.</summary>
    internal JsonObject ExampleMedia(bool includePrivateMetadata, int offset = 0, int limit = int.MaxValue)
    {
        var items = new JsonArray();
        var sources = Sources;
        foreach (var source in sources.Skip(offset).Take(limit))
        {
            bool video = source.Width > 0 && source.Height > 0;
            var item = new JsonObject
            {
                ["id"] = Key(source.Id), ["name"] = Path.GetFileName(source.Path),
                ["duration"] = ExampleTime(source.Length), ["still"] = source.IsStill,
                ["video_streams"] = video ? 1 : 0, ["audio_streams"] = source.HasAudio ? 1 : 0,
                ["video"] = video ? new JsonObject
                {
                    ["width"] = source.Width, ["height"] = source.Height,
                    ["frame_rate"] = ExampleTime(source.Rate)
                } : null,
                ["audio"] = source.HasAudio ? new JsonObject() : null
            };
            if (includePrivateMetadata)
            {
                item["filename"] = source.Path;
                item["path"] = source.Path;
            }
            items.Add((JsonNode)item);
        }
        var page = new JsonObject { ["count"] = sources.Count, ["footages"] = items };
        if (offset + items.Count < sources.Count) page["next_offset"] = offset + items.Count;
        return page;
    }

    /// <summary>Read a page of a specific sequence for the assistant.</summary>
    internal JsonObject AssistantTimeline(ulong sequence, int offset) =>
        ExampleTimeline(new JsonObject { ["sequence"] = Key(sequence) }, offset);

    /// <summary>Describe timeline blocks for the requested sequence and page.</summary>
    private JsonObject ExampleTimeline(JsonObject args, int? offset = null)
    {
        int count = 0;
        string? filter = args["sequence"]?.GetValue<string>();
        ulong? current = session.CurrentSequence;
        var sequences = new JsonArray();
        bool found = filter == null;
        foreach (var sequence in Sequences)
        {
            if (filter != null && Key(sequence.Id) != filter) continue;
            found = true;
            var tracks = new JsonArray();
            Rational contentLength = new(0, 1);
            foreach (var track in Tracks(sequence.Id))
            {
                var clips = new JsonArray();
                foreach (var block in track.Blocks.Where(b => b.IsClip || offset.HasValue && b.Transition != null))
                {
                    if ((Int128)block.End.Numerator * contentLength.Denominator >
                        (Int128)contentLength.Numerator * block.End.Denominator) contentLength = block.End;
                    int ordinal = count++;
                    if (offset is int first && (ordinal < first || ordinal - first >= 100)) continue;
                    var clip = new JsonObject
                    {
                        ["id"] = Key(block.Id), ["name"] = block.Name,
                        ["in"] = ExampleTime(block.Start), ["out"] = ExampleTime(block.End),
                        ["media_in"] = ExampleTime(block.MediaIn), ["enabled"] = block.Enabled
                    };
                    if (block.FootageId is ulong footage) clip["footage"] = Key(footage);
                    if (offset.HasValue)
                    {
                        if (block.IsAdjustment) clip["adjustment"] = true;
                        if (block.Transition is {} transition)
                        {
                            clip["transition"] = transition.Style.ToString();
                            if (transition.Previous != 0) clip["previous"] = Key(transition.Previous);
                            if (transition.Next != 0) clip["next"] = Key(transition.Next);
                        }
                        var links = new JsonArray();
                        foreach (var partner in session.LinkedBlocks(block.Id)) links.Add((JsonNode)Key(partner));
                        clip["linked"] = links;
                    }
                    clips.Add((JsonNode)clip);
                }
                tracks.Add((JsonNode)new JsonObject
                {
                    ["id"] = Key(track.Id), ["kind"] = track.Media.ToString().ToLowerInvariant(),
                    ["index"] = track.Index, ["muted"] = track.Muted, ["locked"] = track.Locked,
                    ["clips"] = clips
                });
            }
            sequences.Add((JsonNode)new JsonObject
            {
                ["id"] = Key(sequence.Id), ["name"] = sequence.Name,
                ["width"] = sequence.Width, ["height"] = sequence.Height,
                ["frame_rate"] = ExampleTime(sequence.FrameRate), ["interlaced"] = sequence.Interlaced,
                ["length"] = ExampleTime(Length(sequence.Id)), ["content_length"] = ExampleTime(contentLength),
                ["tracks"] = tracks
            });
        }
        if (!found) throw new InvalidDataException("Unknown sequence");
        var result = new JsonObject
        {
            ["revision"] = Revision, ["current_sequence"] = current is ulong id ? Key(id) : null,
            ["sequences"] = sequences
        };
        if (offset is int start && count - start > 100) result["next_offset"] = start + 100;
        return result;
    }

    /// <summary>Expose sequence markers as time-labelled tool results.</summary>
    private JsonObject ExampleMarkers()
    {
        var markers = new JsonArray();
        if (session.CurrentSequence == null) return new JsonObject { ["count"] = 0, ["markers"] = markers };
        var sequence = CurrentExampleSequence();
        foreach (var marker in Markers(sequence.Id))
            markers.Add((JsonNode)new JsonObject
            {
                ["name"] = marker.Label, ["time"] = ExampleTime(marker.Time), ["end"] = ExampleTime(marker.Time)
            });
        return new JsonObject { ["count"] = markers.Count, ["markers"] = markers };
    }

    /// <summary>Describe effect types that can be addressed by the example tool protocol.</summary>
    private static JsonObject ExampleEffectTypes()
    {
        var effects = new JsonArray();
        foreach (var type in EditorSession.NodeTypes())
            effects.Add((JsonNode)new JsonObject
            {
                ["type_id"] = type.Id, ["name"] = type.Label, ["category"] = type.Category
            });
        return new JsonObject { ["count"] = effects.Count, ["effects"] = effects };
    }
}
