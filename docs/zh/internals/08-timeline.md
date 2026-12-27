# 08 · 移动、修剪、字幕与多机位

[English](../../internals/08-timeline.md) · [目录](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## 放置片段之前先确定时钟

[`CreateFromMedia`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/SequenceDrop.cs#L9) 接收已有素材记录或文件路径，两者选一。可选的导入、创建序列和放置共用编辑组。第一项提供名称，匹配格式时第一项有画面尺寸的素材提供格式。这里的回退值为 1920 × 1080、30/1。试试先放音频，再放 30000/1001 的视频。不能让代理悄悄决定序列帧率。

## 拖动分成规划与提交

[`PlanMove`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L257) 为参与操作的各段建立视图。拖动时水平时间差与纵向转轨分别输入。[`Destinations`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L102) 在相同媒体类型内计算轨道索引差。把主片段从 V1 拖到 V2，另一个选中视频轨也移动相同的索引差。联动音频可以跟着平移时间，同时留在原音轨。缺少目标轨或目标锁定都会影响映射。

[`Validate`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L184) 对照最新会话、帧率、布局、时间段和链接。[`Apply`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipMove.cs#L206) 关闭吸附复核实际偏移量，建立目标区间并开启编辑组。只换轨时，时间差为零仍是有效操作。把重叠对象当普通片段之前先看转场处理。一起移动完整的一对片段和拆开接缝有不同后果。

修剪时 [`Preview`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipTrim.cs#L72) 接收**绝对边缘位置**。先限制区间，再从包含播放头的吸附候选中找最近位置，距离相同选较早帧。到 [`Apply`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ClipTrim.cs#L82) 时，边缘仍要同时满足新旧计划。假设范围 [40, 90]、请求 95、容差 0，预览得到 90。若提交原始 95，预览和提交就会出现差异。

## 字幕有独立的身份空间

[`CaptionCue`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Captions.cs#L15) 和 CaptionTrack 使用 GUID。时间线轨道和块使用数字 ID。轨道索引只定位某份字幕快照中的一行。不能把界面行号持久化成字幕身份。混合移动可把前后两份字幕文档传给 ClipMove.Apply。撤销后同时核对画面和字幕时间。分别测试隐藏行与锁定行，可见性和可编辑性有各自的字段。

## 同步与切换机位

[`AnalyzeSync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Sync.cs#L7) 先获取分析窗口，再调度源时间或波形任务。带速度的模式会改变波形分析。[`Synchronize`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Sync.cs#L15) 写入前比较分析开始时的文档修订号。要复现过期结果，可以在工作线程运行时修改时间线。旧位置不应覆盖新布局。

[`CameraAt`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Multicam.cs#L19) 按序列时间定位宿主。分别监视宿主片段、机位节点、源序列和机位索引。[`SwitchAngle`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Multicam.cs#L112) 忽略重复选择当前机位的请求。切到另一机位时向 SwitchMulticam 传宿主片段、索引、是否切开以及有理时间。在同一内部位置切换不同机位，分别测试切开与不切开。再平移宿主，核对片段数、源入点、活动机位和音频。

---

[← 07 · 从会话到可撤销的工具调用](07-assistant.md)
