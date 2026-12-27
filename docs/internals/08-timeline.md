# 08 · Moving, trimming, captions and multicam

[中文](../zh/internals/08-timeline.md) · [Contents](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## Create the clock before placing clips

[`CreateFromMedia`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/SequenceDrop.cs#L9) accepts either existing footage records or file paths. It wraps optional import, sequence creation and placement in a media group. The first item supplies a name. The first item with picture dimensions supplies the format when matching. The fallback here is 1920 × 1080 at 30/1. Try an audio file followed by a 30000/1001 video. A proxy must not silently select the sequence rate.

## A drag is a plan followed by a commit

[`PlanMove`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L257) creates a view of the participating spans. During a drag the horizontal delta and vertical transfer are separate inputs. [`Destinations`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L102) computes an index difference within a media type. Dragging the leader from V1 to V2 shifts another selected video lane by the same index difference. An audio partner can move in time while retaining its own lane. A missing destination or a lock can invalidate the mapping.

[`Validate`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L184) compares session, rate, layout, spans and links against current state. [`Apply`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L206) then checks the actual delta with snapping disabled, builds destination intervals and opens a group. A zero time delta is meaningful if tracks change. Inspect transition handling before assuming an overlap is an ordinary clip. Moving a complete pair and opening a seam have different consequences.

For trim, [`Preview`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipTrim.cs#L72) takes an **absolute edge**. It clamps first, then finds the nearest eligible target including the playhead. Ties prefer the earlier frame. At [`Apply`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipTrim.cs#L82) the edge must still fit both plans. With bounds [40, 90], request 95 and tolerance 0, the preview is 90. Committing the raw 95 instead of 90 explains a common preview/commit discrepancy.

## Captions have a separate identity space

[`CaptionCue`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Captions.cs#L15) and CaptionTrack use GUIDs. Timeline tracks and blocks have numeric IDs. A track index locates a row in a particular caption snapshot. Never persist a UI row index as the cue identity. A mixed move can supply Before and After caption documents to ClipMove.Apply. Verify both pictures and cue times after undo. Test with a hidden row and a locked row separately. Visibility and editability have separate fields.

## Synchronization versus angle switching

[`AnalyzeSync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Sync.cs#L7) captures analysis windows before scheduling source-time or waveform work. The speed-aware mode changes waveform analysis. [`Synchronize`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Sync.cs#L15) compares the captured document revision before writing. To reproduce a stale analysis, change the timeline while the worker is running. The old positions should not overwrite the new layout.

[`CameraAt`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Multicam.cs#L19) resolves the host at a sequence time. Keep host clip, camera node, source sequence and angle index in separate watches. [`SwitchAngle`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Multicam.cs#L112) ignores a request for the current angle. For a different one it passes the host clip, index, cut flag and rational time to SwitchMulticam. Compare two different angles at the same interior time, once with cut and once without. Check piece count, media in, active angle and audio after moving the host.

---

[← 07 · From conversation to an undoable tool call](07-assistant.md)
