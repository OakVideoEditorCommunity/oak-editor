namespace Quercus;

public sealed record BinRemovalPlan(string[] ItemNames, string[] SequenceNames, bool Locked, bool NonEmptyFolder)
{
    internal ulong[] Targets { get; init; } = [];
    internal ulong[] Clips { get; init; } = [];
    internal (ulong To, string Input)[] Edges { get; init; } = [];
    public int ClipCount => Clips.Length;
}

public sealed unsafe partial class EditorSession
{
    // Freeze the exact affected set for confirmation. Do not follow A/V links
    // to unrelated media, or cross a sequence boundary into its parent edits.
    public BinRemovalPlan BinRemoval(ulong[] ids)
    {
        var entries = BinEntries().ToDictionary(e => e.Id);
        var targets = ids.Distinct().Order().ToArray();
        if (targets.Length == 0 || targets.Any(id => !entries.ContainsKey(id)))
            throw new ArgumentException("Missing project item");
        var sources = MediaItems().ToDictionary(f => f.Id, f => Path.GetFileName(f.Path));
        var sequences = VideoSequences();
        var downstream = targets.ToHashSet();
        var edges = new List<(ulong To, string Input)>();
        if (sequences.Count > 0)
        {
            using var graph = new GraphHandle(Native.editor_graph_snapshot(session, sequences[0].Id, Native.node_id_invalid()));
            if (graph.IsInvalid) throw new InvalidDataException("Missing project graph");
            var effects = new HashSet<ulong>();
            int count = Native.editor_graph_node_count(graph);
            for (int i = 0; i < count; i++)
            {
                GraphNodeRaw node;
                if (Native.editor_graph_node_at(graph, i, &node) == 0) throw new InvalidDataException("Missing node");
                if ((GraphRole)node.role == GraphRole.Effect) effects.Add(node.id);
            }
            var outgoing = new Dictionary<ulong, List<ulong>>();
            count = Native.editor_graph_edge_count(graph);
            for (int i = 0; i < count; i++)
            {
                GraphEdgeRaw edge;
                if (Native.editor_graph_edge_at(graph, i, &edge) == 0) throw new InvalidDataException("Missing edge");
                if (edge.synthetic != 0) continue;
                if (!outgoing.TryGetValue(edge.from, out var list)) outgoing.Add(edge.from, list = []);
                list.Add(edge.to);
                if (downstream.Contains(edge.from) && effects.Contains(edge.to) && edge.element == -1)
                    edges.Add((edge.to, GraphText((p, n) => Native.editor_graph_edge_input_at(graph, i, p, n))));
            }
            var pending = new Stack<ulong>(targets);
            while (pending.TryPop(out ulong id))
                if (outgoing.TryGetValue(id, out var outputs))
                    foreach (var output in outputs)
                        if (downstream.Add(output) && effects.Contains(output)) pending.Push(output);
        }
        var names = new List<string>();
        var clips = new List<ulong>();
        bool locked = false;
        foreach (var seq in sequences)
        {
            int before = clips.Count;
            foreach (var track in Tracks(seq.Id))
                foreach (var block in track.Blocks)
                    if (block.IsClip && (downstream.Contains(block.Id) ||
                        block.FootageId is ulong source && downstream.Contains(source)))
                    {
                        clips.Add(block.Id);
                        locked |= track.Locked;
                    }
            if (before != clips.Count) names.Add(seq.Name);
        }
        return new(targets.Select(id => entries[id].Folder ?? sources.GetValueOrDefault(id) ?? NodeLabel(id)).ToArray(),
            names.ToArray(), locked, entries.Values.Any(e => e.Parent is ulong parent && targets.Contains(parent)))
            { Targets = targets, Clips = clips.ToArray(), Edges = edges.ToArray() };
    }

    public void RemoveFromBin(ulong[] ids, BinRemovalPlan confirmed)
    {
        var plan = BinRemoval(ids);
        if (plan.Locked || plan.NonEmptyFolder || !plan.Targets.SequenceEqual(confirmed.Targets) ||
            !plan.Clips.SequenceEqual(confirmed.Clips) || !plan.Edges.SequenceEqual(confirmed.Edges) ||
            !plan.ItemNames.SequenceEqual(confirmed.ItemNames) || !plan.SequenceNames.SequenceEqual(confirmed.SequenceNames))
            throw new InvalidOperationException("Project selection changed");
        BeginEditGroup("Remove from project");
        try
        {
            foreach (var clip in plan.Clips)
                RunEdit(EditOperation.DeleteClip, new() { a = clip }, "");
            // Deleting a clip leaves its upstream effects in the graph.
            foreach (var edge in plan.Edges)
                RunEdit(EditOperation.Disconnect, new() { a = edge.To }, edge.Input);
            foreach (var id in plan.Targets)
                RunEdit(EditOperation.DeleteEntry, new() { a = id }, "");
        }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }
}
