using Microsoft.Win32.SafeHandles;

namespace Quercus;

internal sealed class GraphHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Adopt a native graph snapshot.</summary>
    internal GraphHandle(nint address) : base(true) => SetHandle(address);
    /// <summary>Release the native snapshot when its managed owner is done.</summary>
    protected override bool ReleaseHandle()
    {
        Native.editor_graph_release(handle);
        return true;
    }
}

public enum GraphRole { Effect, Sequence, Clip, Footage, Input, Output }
public enum EffectCategory { General, Generator = 2, Math = 4, Color, Distort, Filter, Keying, OpenFx }
public sealed record EffectType(string Id, string Name, bool OpenFx = false)
{
    public string OpenFxGroup { get; init; } = string.Empty;
    public EffectCategory Category { get; init; } = OpenFx ? EffectCategory.OpenFx : EffectCategory.General;
}
public sealed record GraphPort(string Id, string Label, int MediaType, bool Connectable, bool Connected);
public sealed record GraphNode(ulong Id, GraphRole Role, string Type, string Label, bool Enabled,
    bool Protected, bool HasOutput, bool CanStack, IReadOnlyList<GraphPort> Inputs, bool OutputConnected = false);
public sealed record GraphEdge(ulong From, ulong To, string Input, int Element, bool Synthetic);

/// <summary>Snapshot for a video clip. Changes require a fresh view after each edit.</summary>
public sealed class EffectGraph
{
    internal EditorSession Owner { get; }
    public ulong Sequence { get; }
    public ulong Clip { get; }
    public long Revision { get; }
    public IReadOnlyList<GraphNode> Nodes { get; }
    public IReadOnlyList<GraphEdge> Edges { get; }
    public IReadOnlyList<ulong> Chain { get; }
    public bool Locked { get; }
    public IReadOnlyList<ulong> Effects { get; }
    // Disconnected nodes and side branches remain editable, but have no stack index.
    public IReadOnlyList<ulong> OffStack { get; }
    /// <summary>Check whether the graph reports a connection for the requested node.</summary>
    public bool IsConnected(ulong id) =>
        Nodes.Any(n => n.Id == id && (n.OutputConnected || n.Inputs.Any(i => i.Connected))) ||
        Edges.Any(e => !e.Synthetic && (e.From == id || e.To == id));

    internal int SourceOffset { get; }

    /// <summary>Associate graph topology with its clip, session and edit revision.</summary>
    internal EffectGraph(EditorSession owner, ulong sequence, ulong clip, long revision, bool locked,
        GraphNode[] nodes, GraphEdge[] edges, ulong[] chain)
    {
        Owner = owner;
        Sequence = sequence;
        Clip = clip;
        Revision = revision;
        Locked = locked;
        Nodes = Array.AsReadOnly(nodes);
        Edges = Array.AsReadOnly(edges);
        Chain = Array.AsReadOnly(chain);
        var editable = nodes.Where(n => n.Role == GraphRole.Effect && n.CanStack && !n.Protected).Select(n => n.Id).ToHashSet();
        var generators = nodes.Where(n => n.Type == EditorSession.TextType).Select(n => n.Id).ToHashSet();
        // Quercus counts text3 in stack positions because it has a primary input.
        // Keep it in the graph but never expose it for deletion or bypass.
        var stack = chain.Where(editable.Contains).ToArray();
        int source = Array.FindLastIndex(stack, generators.Contains);
        SourceOffset = source + 1;
        Effects = Array.AsReadOnly(stack[SourceOffset..]);
        var connected = chain.ToHashSet();
        OffStack = Array.AsReadOnly(nodes.Where(n => n.Role == GraphRole.Effect && !n.Protected &&
            (!connected.Contains(n.Id) || !n.CanStack) && !generators.Contains(n.Id)).Select(n => n.Id).ToArray());
    }

    /// <summary>Reject edits through a stale, locked or foreign graph.</summary>
    internal void Validate(EditorSession editor)
    {
        if (Owner != editor || Locked) throw new InvalidOperationException("Different or locked graph");
        var live = editor.Graph(Sequence, Clip);
        // Undo then edit can reuse an index. Compare identities and connections too.
        if (live.Locked || Revision != live.Revision || !Chain.SequenceEqual(live.Chain) ||
            !Edges.SequenceEqual(live.Edges) || !Nodes.Select(n => (n.Id, n.Enabled, n.OutputConnected)).SequenceEqual(
                live.Nodes.Select(n => (n.Id, n.Enabled, n.OutputConnected))))
            throw new InvalidOperationException("Graph changed");
    }
}

public sealed unsafe partial class EditorSession
{
    private delegate int GraphString(byte* buffer, nuint capacity);
    /// <summary>Size the UTF-8 buffer through the native getter before decoding.</summary>
    private static string GraphText(GraphString read)
    {
        int count = read(null, 0);
        if (count < 0) throw new InvalidDataException("Missing graph string");
        byte[] bytes = new byte[checked(count + 1)];
        fixed (byte* p = bytes)
            if (read(p, (nuint)bytes.Length) != count) throw new InvalidDataException("Graph string changed");
        return Utf8.GetString(bytes, 0, count);
    }

    /// <summary>Read the complete registered catalog as the Rust host does.
    /// The video stack picker has a narrower list that excludes structural
    /// nodes, transitions and types that require multiple inputs.</summary>
    public static IReadOnlyList<(string Id, string Label, string Category)> NodeTypes()
    {
        string[] categories = ["Output", "Effect", "Generator", "Input", "Math", "Color",
            "Distort", "Filter", "Keying", "OpenFx", "Timeline", "Group"];
        var types = new List<(string, string, string)>();
        int count = Native.effect_factory_count();
        for (int i = 0; i < count; i++)
        {
            int ordinal = Native.effect_factory_category_at(i);
            types.Add((GraphText((p, n) => Native.effect_factory_type_id_at(i, p, n)),
                GraphText((p, n) => Native.effect_factory_name_at(i, p, n)),
                (uint)ordinal < categories.Length ? categories[ordinal] : ""));
        }
        count = Native.effect_factory_dynamic_count();
        for (int i = 0; i < count; i++)
            types.Add((GraphText((p, n) => Native.effect_factory_dynamic_type_id_at(i, p, n)),
                GraphText((p, n) => Native.effect_factory_dynamic_name_at(i, p, n)),
                GraphText((p, n) => Native.effect_factory_dynamic_sub_category_at(i, p, n))));
        return types;
    }

    private static Lazy<IReadOnlyList<EffectType>> videoEffects = new(ReadVideoEffects);

    /// <summary>List effects available to the current editor backend.</summary>
    public static IReadOnlyList<EffectType> VideoEffects() => videoEffects.Value;

    /// <summary>Build the effect catalog from native type descriptors.</summary>
    private static IReadOnlyList<EffectType> ReadVideoEffects()
    {
        const ulong video = 2, hidden = 8;
        var types = new List<EffectType>();
        int count = Native.effect_factory_count();
        for (int i = 0; i < count; i++)
        {
            if ((Native.effect_factory_flags_at(i) & (video | hidden)) != video) continue;
            string type = GraphText((p, n) => Native.effect_factory_type_id_at(i, p, n));
            // These multi-input video nodes lack the primary stack input.
            if (type is "org.olivevideoeditor.Olive.transition" or "org.olivevideoeditor.Olive.dissolve"
                or "org.olivevideoeditor.Olive.keymix") continue;
            types.Add(new(type,
                GraphText((p, n) => Native.effect_factory_name_at(i, p, n)))
            {
                Category = Native.effect_factory_category_at(i) switch
                {
                    int category and (2 or >= 4 and <= 9) => (EffectCategory)category,
                    _ => EffectCategory.General
                }
            });
        }
        AddOpenFx(types);
        return types.AsReadOnly();
    }

    /// <summary>Capture node and edge state for the specified clip.</summary>
    public EffectGraph Graph(ulong sequence, ulong clip)
    {
        CheckAccess();
        var track = Tracks(sequence).Single(t => t.Media == TrackMedia.Video && t.Blocks.Any(b => b.Id == clip && b.IsClip));
        using var graph = new GraphHandle(Native.editor_graph_snapshot(session, sequence, clip));
        if (graph.IsInvalid) throw new InvalidOperationException("Missing clip graph");
        var nodes = new GraphNode[Native.editor_graph_node_count(graph)];
        for (int i = 0; i < nodes.Length; i++)
        {
            GraphNodeRaw raw;
            if (Native.editor_graph_node_at(graph, i, &raw) == 0) throw new InvalidDataException("Graph node");
            var inputs = new GraphPort[raw.input_count];
            for (int j = 0; j < inputs.Length; j++)
            {
                GraphPortRaw port;
                if (Native.editor_graph_port_at(graph, i, j, &port) == 0) throw new InvalidDataException("Graph port");
                inputs[j] = new(GraphText((p, n) => Native.editor_graph_port_id_at(graph, i, j, p, n)),
                    GraphText((p, n) => Native.editor_graph_port_label_at(graph, i, j, p, n)), port.media_type,
                    port.connectable != 0, port.connected != 0);
            }
            nodes[i] = new(raw.id, (GraphRole)raw.role,
                GraphText((p, n) => Native.editor_graph_node_type_at(graph, i, p, n)),
                GraphText((p, n) => Native.editor_graph_node_label_at(graph, i, p, n)),
                raw.enabled != 0, raw.protected_ != 0, raw.has_output != 0, Native.effect_input_id(project, raw.id, null, 0) > 0, Array.AsReadOnly(inputs), raw.output_connected != 0);
        }
        var edges = new GraphEdge[Native.editor_graph_edge_count(graph)];
        for (int i = 0; i < edges.Length; i++)
        {
            GraphEdgeRaw raw;
            if (Native.editor_graph_edge_at(graph, i, &raw) == 0) throw new InvalidDataException("Graph edge");
            edges[i] = new(raw.from, raw.to, GraphText((p, n) => Native.editor_graph_edge_input_at(graph, i, p, n)),
                raw.element, raw.synthetic != 0);
        }
        var chain = new ulong[Native.effect_chain_count(project, clip)];
        for (int i = 0; i < chain.Length; i++) chain[i] = Native.effect_chain_at(project, clip, i);
        bool readOnly = track.Locked || HasLockedConsumer(sequence, nodes);
        return new(this, sequence, clip, Native.editor_graph_revision(graph), readOnly, nodes, edges, chain);
    }

    // A shared effect can feed clips outside the current canvas, even in a
    // different sequence. Traverse real edges only, never synthetic output links.
    /// <summary>Check downstream consumers before modifying a shared effect.</summary>
    private bool HasLockedConsumer(ulong sequence, GraphNode[] nodes)
    {
        var shared = nodes.Where(n => n.Role == GraphRole.Effect).Select(n => n.Id).ToHashSet();
        if (shared.Count == 0) return false;
        using var all = new GraphHandle(Native.editor_graph_snapshot(session, sequence, Native.node_id_invalid()));
        if (all.IsInvalid) throw new InvalidDataException("Missing project graph");
        var incoming = new Dictionary<ulong, List<ulong>>();
        int count = Native.editor_graph_edge_count(all);
        for (int i = 0; i < count; i++)
        {
            GraphEdgeRaw edge;
            if (Native.editor_graph_edge_at(all, i, &edge) == 0) throw new InvalidDataException("Project edge");
            if (edge.synthetic != 0) continue;
            if (!incoming.TryGetValue(edge.to, out var list)) incoming.Add(edge.to, list = []);
            list.Add(edge.from);
        }
        var pending = new Stack<ulong>(VideoSequences().SelectMany(s => Tracks(s.Id))
            .Where(t => t.Locked).SelectMany(t => t.Blocks).Select(b => b.Id));
        var visited = new HashSet<ulong>();
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id)) continue;
            if (shared.Contains(id)) return true;
            if (incoming.TryGetValue(id, out var inputs))
                foreach (ulong from in inputs) pending.Push(from);
        }
        return false;
    }

    /// <summary>Remove the selected edge from a validated graph.</summary>
    public void Disconnect(EffectGraph graph, GraphEdge edge)
    {
        graph.Validate(this);
        if (edge.Synthetic || edge.Element != -1 || !graph.Edges.Contains(edge))
            throw new ArgumentException("Not a scalar connection", nameof(edge));
        RunEdit(EditOperation.Disconnect, new() { a = edge.To }, edge.Input);
    }

    /// <summary>Connect an output to the destination’s named input.</summary>
    public void Connect(EffectGraph graph, ulong from, ulong to, string input)
    {
        graph.Validate(this);
        if (!graph.Nodes.Any(n => n.Id == from && n.HasOutput) ||
            !graph.Nodes.Any(n => n.Id == to && n.Inputs.Any(p => p.Id == input && p.Connectable)))
            throw new ArgumentException("Invalid ports");
        byte[] bytes = Utf8.GetBytes(input);
        fixed (byte* p = bytes)
            if (Native.editor_graph_can_connect(session, from, to, p, (nuint)bytes.Length, -1) == 0)
                throw new InvalidOperationException("Connection rejected");
        ConnectNodes(from, to, input);
    }

    /// <summary>Translate node IDs and a socket name into a native graph edit.</summary>
    internal void ConnectNodes(ulong from, ulong to, string input) =>
        RunEdit(EditOperation.Connect, new() { a = from, b = to }, input);

    public const string Dissolve = "org.olivevideoeditor.Olive.dissolve";
    public const string KeyMix = "org.olivevideoeditor.Olive.keymix";

    /// <summary>Create a mixer node outside the linear stack.</summary>
    public ulong AddMixNode(EffectGraph graph, string type)
    {
        graph.Validate(this);
        if (type is not (Dissolve or KeyMix)) throw new ArgumentException("Expected a mixer");
        return RunEdit(EditOperation.CreateNode, new() { a = graph.Clip, x = 310 * graph.Nodes.Count, y = 58 }, type).primary;
    }

    /// <summary>Remove a mixer from the validated topology.</summary>
    public void RemoveMixNode(EffectGraph graph, ulong id)
    {
        graph.Validate(this);
        if (!graph.OffStack.Contains(id) || graph.IsConnected(id) ||
            !graph.Nodes.Any(n => n.Id == id && n.Type is Dissolve or KeyMix))
            throw new ArgumentException("Disconnect the mixer first");
        RunEdit(EditOperation.RemoveNode, new() { a = id }, "");
    }

    /// <summary>Add an effect by its registered type identifier.</summary>
    public ulong InsertEffect(EffectGraph graph, string type)
    {
        graph.Validate(this);
        if (!VideoEffects().Any(t => t.Id == type))
            throw new ArgumentException("Expected a stackable video effect", nameof(type));
        return RunEdit(EditOperation.EffectInsert, new() { a = graph.Clip, track_index = (nuint)(graph.SourceOffset + graph.Effects.Count) }, type).primary;
    }

    /// <summary>Dispatch a stack change against the current graph revision.</summary>
    public void ChangeEffect(EffectGraph graph, ulong id, EditOperation op, int index = 0, bool enabled = true)
    {
        graph.Validate(this);
        if (!graph.Effects.Contains(id) && !(op == EditOperation.EffectSetEnabled && graph.OffStack.Contains(id)
            && graph.Nodes.Single(n => n.Id == id).CanStack))
            throw new ArgumentException("Effect outside stack", nameof(id));
        if (op == EditOperation.EffectSetEnabled)
            RunEdit(op, new() { a = id, enabled = enabled ? (byte)1 : (byte)0 }, "");
        else if (op == EditOperation.EffectRemove)
            RunEdit(op, new() { a = graph.Clip, b = id }, "");
        else if (op == EditOperation.EffectMove && index >= 0 && index < graph.Effects.Count)
        {
            RunEdit(op, new() { a = graph.Clip, b = id, track_index = (nuint)(graph.SourceOffset + index) }, "");
        }
        else throw new ArgumentException("Invalid effect operation");
    }
}
