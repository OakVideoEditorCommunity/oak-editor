namespace Quercus;

public enum VideoGenerator { ColorBars, Shape, Solid, Empty, Adjustment }

public sealed unsafe partial class EditorSession
{
    internal const string TextType = "org.olivevideoeditor.Olive.text3";

    /// <summary>Reject empty or unsupported text before native title creation.</summary>
    internal static void CheckTitle(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Contains('\0')) throw new ArgumentException("NUL in title");
    }

    /// <summary>Require a positive title interval with representable endpoints.</summary>
    internal static void CheckTitleRange(Rational rate, long start, long end)
    {
        if (start < 0 || end <= start || end > int.MaxValue || rate.Numerator <= 0 || rate.Denominator <= 0 ||
            (Int128)end * rate.Denominator * 48000 > (Int128)long.MaxValue * rate.Numerator)
            throw new ArgumentOutOfRangeException(nameof(end));
        // The native timeline stores reduced fractions with signed 32-bit components.
        // Verify that this frame can be represented as a key time.
        void Exact(long frame) => KeyTime(new(checked(frame * rate.Denominator), rate.Numerator));
        Exact(start);
        Exact(end);
        Exact(end - start);
    }

    /// <summary>Check that surrounding timeline gaps remain representable after placement.</summary>
    internal static void CheckTitleGaps(IEnumerable<ClipMove.Span> blocks, Rational rate, long start, long end)
    {
        long left = 0, right = long.MaxValue;
        foreach (var block in blocks)
        {
            if (block.End <= start) left = Math.Max(left, block.End);
            else if (block.Start >= end) right = Math.Min(right, block.Start);
            else throw new InvalidOperationException("Occupied track");
        }
        if (start > left) CheckTitleRange(rate, 0, start - left);
        if (right != long.MaxValue && end < right) CheckTitleRange(rate, 0, right - end);
    }

    /// <summary>Use an unoccupied video range or append one new video track in the same undo step.</summary>
    public ulong PlaceTitle(ulong sequence, ulong? track, long start, long end, string value, bool overwrite = false,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        CheckTitle(value);
        return PlaceGenerated(sequence, track, start, end, value, null, overwrite, parameters);
    }

    /// <summary>Map a built-in generator choice to its registered node type.</summary>
    internal static string GeneratorType(VideoGenerator generator) => "org.olivevideoeditor.Olive." + (generator switch
    {
        VideoGenerator.Solid or VideoGenerator.Empty => "solidgenerator",
        VideoGenerator.Adjustment => "adjustment",
        VideoGenerator.Shape => "shape",
        VideoGenerator.ColorBars => "colorbars",
        _ => throw new ArgumentOutOfRangeException(nameof(generator))
    });

    /// <summary>Place generated content on a chosen or automatically resolved video track.</summary>
    public ulong PlaceGenerator(ulong sequence, ulong? track, long start, long end, VideoGenerator generator, bool overwrite = false) =>
        PlaceGenerated(sequence, track, start, end, GeneratorType(generator), generator, overwrite);

    public const string CompositionType = "org.oakvideoeditor.composition";

    public ulong PlaceComposition(ulong sequence, long start, long end, string sceneId, string name) =>
        PlaceComposition(sequence, start, end, sceneId, name, null);

    public ulong PlaceComposition(ulong sequence, long start, long end, string sceneId, string name, ulong? track)
    {
        if (!Guid.TryParseExact(sceneId, "N", out _)) throw new ArgumentException(nameof(sceneId));
        return PlaceGenerated(sequence, track, start, end, CompositionType, null, false, sceneId: sceneId, sceneName: name);
    }

    /// <summary>Share timeline placement and initial field application across generated sources.</summary>
    private ulong PlaceGenerated(ulong sequence, ulong? track, long start, long end, string value,
        VideoGenerator? generator, bool overwrite, IReadOnlyDictionary<string, string>? parameters = null, string? sceneId = null, string? sceneName = null)
    {
        CheckAccess();
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        CheckTitleRange(rate, start, end);
        var lanes = Tracks(sequence).Where(t => t.Media == TrackMedia.Video).ToArray();
        int index = lanes.Length;
        if (track.HasValue)
        {
            var lane = lanes.Single(t => t.Id == track);
            if (lane.Locked) throw new InvalidOperationException("Locked video track");
            if (!overwrite) CheckTitleGaps(ClipMove.Spans([lane], rate), rate, start, end);
            index = lane.Index;
        }
        SelectSequence(sequence);
        ReadOnlySpan<byte> label = generator == VideoGenerator.Adjustment ? "Add adjustment layer"u8 :
            sceneId != null ? "Link composition"u8 : generator == null ? "Create text clip"u8 : "Create generator clip"u8;
        fixed (byte* p = label)
            if (Native.undo_group_begin(p, (nuint)label.Length) == 0)
                throw new InvalidOperationException("An undo group is already open");
        ulong clip;
        try
        {
            if (!track.HasValue) track = AddTrack(TrackMedia.Video);
            else if (overwrite) ClearOverwrites(sequence, [(track.Value, start, end)]);
            // An adjustment consumes the composite beneath the block. Attaching
            // a generator source would replace that composite with new pixels.
            if (generator == VideoGenerator.Adjustment)
                clip = RunEdit(EditOperation.CreateAdjustmentLayer,
                    new() { a = track.Value, in_ts = start, out_ts = end }, "").primary;
            else
            {
                // CreateNode participates in the group, so undo removes the
                // source node as well as its edge, clip and optional new track.
                ulong node;
                if (generator != null || sceneId != null)
                {
                    node = RunEdit(EditOperation.CreateNode, new() { a = sequence }, value).primary;
                    if (sceneId != null)
                    {
                        var key = "scene_id"u8;
                        fixed (byte* p = key)
                            RunEdit(EditOperation.SetNodeTextValue, new() { a = node, element = -1,
                                input_id = (nint)p, input_id_len = (nuint)key.Length }, sceneId);
                    }
                    // Use a transparent solid as an editable placeholder. Unlike a
                    // timeline gap it can be trimmed, moved and given effects.
                    if (generator == VideoGenerator.Empty)
                    {
                        var input = "color_in"u8;
                        fixed (byte* p = input)
                            RunEdit(EditOperation.SetNodeStandardValue, new() { a = node, element = -1,
                                input_id = (nint)p, input_id_len = (nuint)input.Length,
                                node_value = ParameterValue.Parse(ParameterKind.Color, "0 0 0 0") }, "");
                    }
                }
                else
                {
                    node = RunEdit(EditOperation.CreateTextFootage, new(), "").primary;
                    var key = "plain_text_in"u8;
                    fixed (byte* p = key)
                        RunEdit(EditOperation.SetNodeTextValue, new() { a = node, element = -1,
                            input_id = (nint)p, input_id_len = (nuint)key.Length }, value);
                }
                clip = RunEdit(generator == null && sceneId == null ? EditOperation.PlaceTextClip : EditOperation.PlaceGeneratorClip,
                    new() { a = node, in_ts = start, out_ts = end, track_index = (nuint)index }, "").primary;
                if (!string.IsNullOrWhiteSpace(sceneName))
                    ClipCommand(sequence, [clip], EditOperation.RenameBlocks, sceneName, 1, 0);
                if (parameters is { Count: > 0 })
                {
                    var graph = Graph(sequence, clip);
                    var title = Title(graph) ?? throw new InvalidOperationException("Missing text generator");
                    foreach (var (id, text) in parameters.OrderBy(p => p.Key == "auto_size_in" ? 0 : 1))
                        SetParameter(graph, title.Node, id, id == "args_in" ? 1 : -1, text);
                }
            }
        }
        catch
        {
            if (Native.undo_group_abort() == 0) throw new InvalidOperationException("Generator rollback failed");
            throw;
        }
        if (Native.undo_group_end() == 0) throw new InvalidOperationException("Generator history commit failed");
        return clip;
    }

    /// <summary>Measure rendered text at an exact animation time.</summary>
    public (int Width, int Height) TitleExtent(ulong node, Rational time)
    {
        CheckAccess();
        int width, height;
        if (Native.editor_text_extent(session, node, time, &width, &height) == 0)
            throw new ArgumentException("Invalid text generator or time");
        return (width, height);
    }

    /// <summary>Locate the editable text node and current value for this graph.</summary>
    public (ulong Node, string Text)? Title(EffectGraph graph)
    {
        CheckAccess();
        if (graph.Owner != this) throw new ArgumentException("Different session");
        var titles = graph.Nodes.Where(n => n.Type == TextType && graph.Chain.Contains(n.Id)).ToArray();
        if (titles.Length != 1) return null;
        var node = titles[0].Id;
        if (Native.editor_text_has_caption_design(session, node) != 0) return null;
        var field = Parameters(graph, node).Single(p => p.Id == "plain_text_in" && p.Element == -1);
        return (node, field.Value);
    }

    /// <summary>Check the original title before applying replacement text.</summary>
    public void ReviseTitle(EffectGraph graph, string original, string value)
    {
        CheckTitle(value);
        graph.Validate(this);
        if (Title(graph) is not { } title || title.Text != original)
            throw new InvalidOperationException("Text clip changed");
        SetParameter(graph, title.Node, "plain_text_in", -1, value);
    }
}
