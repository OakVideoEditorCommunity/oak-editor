# 04 · 播放时钟、队列与帧的所有权

[English](../../internals/04-playback.md) · [目录](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## 一帧画面有三种时间

分清用户请求的播放头、声卡消耗到的位置、显示器实际呈现的画面。单独计算两次渲染提交的间隔，无法回答这三个问题。两个查看器共享播放控制器。从 [`Start`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PreviewTransport.cs#L26) 进入，跟到内部的 [`PlayOnce`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PreviewTransport.cs#L104)。

```text
MixAsync → output.Exchange → Queued ──────┐
cursor (end of submitted audio) ──────────┴→ sample → ClockFrame → Viewer.Tick
Stopwatch (silent playback) ──────────────────┘                      ↓
                                      plane.RequestFrame ← Publish ← DisplayFrame
```

有声音时首次混音最多请求 24000 个采样帧。`cursor` 随提交推进，减去排队量才估算出设备位置。无声时把经过时间换算到同一个 48000 Hz 标尺。对非负采样位置，目标帧为 `floor(sample × fps_num / (48000 × fps_den))`。乘法用 Int128。轮询一次，目标可能已经跨过多帧。

**算例。** cursor 为 48000、队列里还有 12000 时，设备约在 0.75 秒，即 30 fps 的第 22 帧。直接显示第 30 帧就会音画超前。空队列可能意味着混音在等解码。停滞检测要把这种情况和队列有数据却一直不消耗区分开。

## 跨过一次 await 追踪请求

1. [`Tick`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L458) 更新目标。到 [`reuse / share`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L511) 查看活动查看器、缓存、重试时间和示波器选择。示波器需要像素。本版共享图像尝试回退后会等待两秒再试。
2. [`PlaybackFrame`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PlaybackPrefetch.cs#L41) 回收跳过的位置。队首必须同时匹配位置和修订号。未命中时清队列并调用 [`RenderSharedAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L102)。即使另一次定位替代了界面请求，文档仍跟踪底层任务。
3. [`render_preview_f32_or_fd`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Viewer.cs#L194) 同时接收浮点目标缓冲和元数据。[`DisplayFrame`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Viewer.cs#L8) 有两种表示。有 External 时 Pixels 为空，消费方拥有一次性句柄。否则读取像素。返回信号区分 SDR 和 PQ，与帧的传递方式独立。
4. [`Publish`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L533) 把待处理图像交给查看器，随后请求显示。观察旧句柄在 [`Dispose`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.cs#L65) 的释放。原生计算完成后才取消也需要清理。[`ProjectDocument.Dispose`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L469) 等待底层任务，再释放会话。若在这里等待还需要当前界面线程调度的后续代码，就会死锁。

## 为什么容量很大的队列也可能为空

[`PrefetchDepth`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/PreviewSurface.cs#L17) 给出容量。[`QueueUpcoming`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/PlaybackPrefetch.cs#L58) 串行补充队列。前一个任务必须成功结束且返回外部图像。时钟、播放范围终点和缓存也限制入队。`Refill` 除了修订号还检查对象身份。跳走再跳回，同一帧号可能已经换了一条队尾。

**性能实验。** 固定光栅尺寸，分别测单片段、双片段叠加、单片段加 CPU 效果。记录排队采样数、请求位置、完成位置、External 是否存在和 [`SamplePresentationFps`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Viewer.Presentation.cs#L50)。3840 × 2160 的 RGBA 浮点缓冲为 126.56 MiB，30 fps 每帧完整复制一次的有效数据量约 3.71 GiB/s。这只是成本估算。判断插件是否拖慢播放之前，先查原生传输点，确认复制实际发生。

---

[← 03 · 一次分割、编辑组与撤销](03-edit.md) · [05 · 节点图、效果栈与参数事务 →](05-effects.md)
