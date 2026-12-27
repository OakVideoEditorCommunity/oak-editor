# 05 · Graph, stack and parameter transactions

[中文](../zh/internals/05-effects.md) · [Contents](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## Three views of one clip

Start with [`GraphPort / GraphNode / GraphEdge`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EffectGraph.cs#L22). A node ID identifies an instance. Type identifies the operation. Label is presentation. In an edge, `To` plus `Input` and `Element` selects a destination socket. Comparing only From and To loses the distinction between two inputs on the same node. Inspect `Synthetic` before translating a UI line into an edit.

* **Graph** — Nodes and Edges describe topology. A node can exist while contributing nothing to the selected output. Walk upstream from the output to check reachability.
* **Chain** — an ordered path through the graph. A multi-input operation can have dependencies outside that path.
* **Effects** — [`stack projection`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EffectGraph.cs#L58) filters editable nodes and accounts for text generation through SourceOffset. Text has a primary input and can occupy a native position. Deleting slot zero by inspector index alone risks addressing the generator. OffStack retains additional candidates for graph editing.

[`Validate`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EffectGraph.cs#L71) checks the owner, lock, revision, chain, edges and selected node state. Try undoing one insertion and inserting a different node. An equal history depth can now describe a different graph. Refresh the view before building a second command.

## What happens during a slider drag?

```text
BeginParameterGesture → BeginExtensionGroup
  PreviewParameter(view, node, field, value) × N
  target = (sequence, clip, node, input, element)
EndParameterGesture(commit) → FinishExtensionGroup
```

[`BeginParameterGesture`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ParameterGesture.cs#L13) borrows the exclusive extension transaction slot. [`PreviewParameter`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ParameterGesture.cs#L20) accepts a static field. The first write uses the caller’s graph. Subsequent writes reacquire it because the previous preview may have changed the revision. Changing socket during the drag is rejected. Keyed parameters require their own time-aware path.

[`EndParameterGesture`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ParameterGesture.cs#L35) closes the group. Compare commit and cancellation using one undo, then reopen the project. Also exercise closing the document during the gesture. Disposal ends it with false. Autosave should never expose intermediate slider positions as independent edits.

## When a plug-in appears to do nothing

Check discovery, instance creation, output connectivity, enabled state, parameter element and time, then compare render backends on the same frame. [`OpenFxRender.Scope`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Viewer.cs#L188) surrounds native preview. An entry in the effect catalog proves only discovery. Use a built-in effect as a control and log IDs and status, keeping registration fields out of traces.

---

[← 04 · Playback clocks, queues and frame ownership](04-playback.md) · [06 · Recovery, project libraries and export →](06-storage.md)
