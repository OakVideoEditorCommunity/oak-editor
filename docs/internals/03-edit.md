# 03 · A cut, an edit group and undo

[中文](../zh/internals/03-edit.md) · [Contents](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## Reproducer and units

Use a disposable sequence at 30000/1001 fps. Place linked V1 and A1 clips across frame 30 and a cue covering frames 20 through 39 on S1. Target all three and stop at frame 30. The cut is at 30 × 1001 / 30000 = 1.001 seconds. At 48 kHz this point is sample 48048. Rounding the frame rate to 30 would shift it by 48 samples.

```text
Ctrl+K → Workspace.SplitTargets → TimelineView.SplitSelection
       → Workspace.Change → ProjectDocument.Split → ProjectDocument.Change
       → EditorSession.SplitTargets
           ├─ captions → SplitAt → ReplaceCaptions
           └─ blocks   → SplitSelected → RunEdit → Native.editor_edit
       ← Edited → refresh → Seek
```

## Read down the stack

* [`Ctrl+K`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L1359) requires the command to be enabled. Check the text focus guard above it. [`SplitTargets`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/TrackControls.cs#L143) reads the transport clock only when the sequence viewer is active. Otherwise it uses the viewer position. A source preview playing elsewhere must not move the cut.
* [`SplitSelection`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/TrackControls.cs#L40) converts hits back to **track IDs** and adds eligible cue tracks. [`Spans`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Timeline.cs#L17) compares rational cross products using Int128. Both inequalities are strict. A cut on an existing edge cannot produce a zero-length child.
* [`Workspace.Change`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L888) flushes pending forms, stops playback and ends the overlay. [`ProjectDocument.Change`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L266) manages document state. The identical names can hide two distinct stack frames. `BeginChange` advances Revision, marks dirty and invalidates the journal **before** calling the command. Only a normal return reaches `Edited` here. A revision is an invalidation token, not a count of successful cuts.
* [`EditorSession.SplitTargets`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Timeline.cs#L240) reads tracks again and resolves **block IDs**. It converts subtitle track IDs to indices for the caption model. If cues change, replacement and the linked clip split share an edit group. Otherwise the native cut can run directly. A cue-only cut can complete without entering the native clip command.
* [`SplitSelected`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Timeline.cs#L265) pins the ID array and passes its length and `in_ts`. [`RunEdit`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EditCommands.cs#L65) selects a UTF-8 field according to the operation and converts a nonzero status into `EditException`. The pointer is borrowed only during the fixed scope. To follow operation 24 into Rust, search for `SplitClipsPreservingLinks` in the engine.

## Check the result in both directions

Inspect the graph after the cut. Check the left and right link sets independently, the source in-point on the right, and the cue boundary. Undo once. All three should return together. Redo, lock A1, and try another interior cut. Compare the track set at the UI boundary with the final ID array. Repeat exactly on an edge with no spanning cue. Expect no new pieces.

[`HistoryStep`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/JournalHistory.cs#L19) prefers native undo/redo. When unavailable it can request library revision replay. [`EditException`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L897) handling refreshes state before propagating the error. A native error can arrive after a commit. Inspect the refreshed graph before deciding to retry.

---

[← 02 · Reading a code-built interface](02-ui.md) · [04 · Playback clocks, queues and frame ownership →](04-playback.md)
