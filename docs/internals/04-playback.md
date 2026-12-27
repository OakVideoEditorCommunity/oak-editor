# 04 · Playback clocks, queues and frame ownership

[中文](../zh/internals/04-playback.md) · [Contents](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## A frame has three different times

Distinguish the playhead requested by the user, the position consumed by the audio device and the picture actually presented. Measuring the interval between render submissions answers none of these on its own. Both viewers share a transport. Start with [`Start`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PreviewTransport.cs#L26) and follow the nested [`PlayOnce`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PreviewTransport.cs#L104).

```text
MixAsync → output.Exchange → Queued ──────┐
cursor (end of submitted audio) ──────────┴→ sample → ClockFrame → Viewer.Tick
Stopwatch (silent playback) ──────────────────┘                      ↓
                                      plane.RequestFrame ← Publish ← DisplayFrame
```

With sound, the first mix requests at most 24000 sample frames. `cursor` advances on submission. Subtract the queued frames to estimate the device position. Without audio, elapsed time is mapped to the same 48000 Hz scale. For a nonnegative sample index the target frame is `floor(sample × fps_num / (48000 × fps_den))`. The multiplication uses Int128. A poll can land several frames ahead.

**Example.** With cursor 48000 and queue 12000, the device is near 0.75 s, or frame 22 at 30 fps. Displaying frame 30 would lead the sound. An empty queue can mean the mixer is waiting on a decode. The stall detector distinguishes this from queued samples that never drain.

## Follow one request across an await

1. [`Tick`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L458) changes the target. At [`reuse / share`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L511) inspect the active viewer, cache, retry deadline and scope selection. Scopes consume pixels. A failed attempt to obtain a shared image backs off for two seconds at this revision.
2. [`PlaybackFrame`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PlaybackPrefetch.cs#L41) retires skipped positions. The front must match both position and revision. A miss discards the queue and calls [`RenderSharedAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L102). The document tracks the underlying task even if a seek replaces the UI request.
3. [`render_preview_f32_or_fd`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Viewer.cs#L194) accepts both a float destination and metadata. [`DisplayFrame`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Viewer.cs#L8) has two representations. With External present, Pixels is empty and the consumer owns a single-use handle. Otherwise use the pixels. The signal distinguishes SDR and PQ, independently of the transport.
4. [`Publish`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L533) transfers the pending image to the viewer, then requests presentation. Watch the old handle at [`Dispose`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L65). Cancellation after native completion still requires cleanup. [`ProjectDocument.Dispose`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L469) waits on raw worker tasks before releasing the session. Waiting on continuations that require the blocked dispatcher here would deadlock.

## Why a deep queue may be empty

[`PrefetchDepth`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/PreviewSurface.cs#L17) gives a capacity. [`QueueUpcoming`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PlaybackPrefetch.cs#L58) grows the queue serially. The previous task must have completed successfully with an external image. The clock, range end and cache further constrain admission. `Refill` checks object identity as well as revision. Seeking away and back can recreate the same frame number with a different tail.

**Profiling exercise.** Compare one clip, two overlapping clips and one clip with a CPU effect at the same raster. Record queued samples, requested position, completed position, External presence and [`SamplePresentationFps`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.Presentation.cs#L50). A 3840 × 2160 RGBA float buffer is 126.56 MiB. At 30 fps one full copy per frame moves about 3.71 GiB/s of payload. That is a cost model, not evidence that a copy occurred. Inspect native transfer points before attributing a slowdown to the plug-in.

---

[← 03 · A cut, an edit group and undo](03-edit.md) · [05 · Graph, stack and parameter transactions →](05-effects.md)
