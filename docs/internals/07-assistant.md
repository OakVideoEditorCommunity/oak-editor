# 07 · From conversation to an undoable tool call

[中文](../zh/internals/07-assistant.md) · [Contents](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## Four records worth comparing

Compare the visible chat, stored turns, the outbound message array and the actual project graph. A displayed tool label can survive a restart even when its original payload is absent from the next request. An interrupted response can follow a successful edit. Treat the graph as authoritative for what happened.

```text
RunAssistantQueueAsync → RunAssistantOnceAsync → AskAsync
  history + environment + allowed tools → CompleteAsync
    text delta → panel
    tool_calls → validate → read / write → result → next model request
```

[`RunAssistantQueueAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/AssistantPanel.cs#L849) waits for restoration and rechecks scope, generation and cancellation before starting. At [`TypeAnswer`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/AssistantPanel.cs#L1101) inspect the supplied callbacks. [`PrependConversation`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AssistantConversation.cs#L16) walks backwards and inserts at the front, preserving user/assistant order. Historical tools are rendered as text and unfinished turns are marked.

[`AskAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Assistant.cs#L152) assembles context and selects tool sets. Compare autonomous registration with the other branches before diagnosing a missing tool. [`CompleteAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AssistantStream.cs#L114) handles transport. Individual deltas may be fragments. Inspect the completed tool arguments after assembly. Keep API keys, prompts, paths and image bytes out of diagnostic output.

## Trace clip_trim without a paid request

Read [`Call`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AutonomousTools.cs#L70) and [`clip_trim`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AutonomousClips.cs#L42) together. For a still on `[2, 5)` seconds at 25 fps, consider an end of 8 seconds. With no intervening neighbor, the requested exclusive edge is frame 200 and the intended length is 150 frames. The clip ID is the timeline instance. Passing the bin ID would select the wrong namespace.

1. Check the active context, resolve the registered schema and distinguish reads from writes. A write rechecks the context inside the apply callback.
2. Supply exactly one edge. The tool plans a linked trim, converts seconds to frames, checks the feasible interval and skips unchanged values. [`Trim`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L179) applies the plan through the document. The result identifies affected clips.
3. Inspect document revision and native history together. A thrown exception with changed state marks an uncertain write. Retry the model request only when appropriate. Do not replay the edit just because its narration was interrupted.

[`ContextRejected`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Assistant.cs#L406) allows up to three reductions here, provided output has not started and reduction succeeds. [`NotifyChange`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Assistant.cs#L416) can discard stale response text and continue. Neither action undoes a prior tool write. Test separately with rejected context, cancellation after a tool and a manual timeline edit while awaiting a reply.

---

[← 06 · Recovery, project libraries and export](06-storage.md) · [08 · Moving, trimming, captions and multicam →](08-timeline.md)
