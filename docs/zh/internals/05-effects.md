# 05 · 节点图、效果栈与参数事务

[English](../../internals/05-effects.md) · [目录](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## 同一片段的三种视图

从 [`GraphPort / GraphNode / GraphEdge`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EffectGraph.cs#L22) 读起。节点 ID 表示实例，Type 表示操作，Label 用于显示。一条边的 `To` 加上 `Input` 和 `Element` 才能定位目标插口。只比 From 和 To 会混淆同一节点上的两个输入。把界面连线转换成编辑命令前还要看 `Synthetic`。

* **图**。Nodes 和 Edges 描述拓扑。一个节点可以存在却不影响所选输出。要检查可达性，从输出沿边逆向追溯。
* **链**。图中的一条有序路径。多输入操作可能依赖这条路径以外的节点。
* **效果栈**。[`stack projection`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EffectGraph.cs#L58) 过滤可编辑节点，通过 SourceOffset 处理文字生成器。文字节点有主输入，可能占据一个原生位置。直接按检查器序号删除第零项可能误指向生成器。OffStack 保存图编辑还需要的其他候选节点。

[`Validate`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EffectGraph.cs#L71) 检查所有者、锁、修订号、链、边和部分节点状态。试着撤销一次插入，再插入另一种节点。此时历史深度相等也可能对应不同的图。构造第二个命令前应重新获取视图。

## 拖动一次滑块会发生什么？

```text
BeginParameterGesture → BeginExtensionGroup
  PreviewParameter(view, node, field, value) × N
  target = (sequence, clip, node, input, element)
EndParameterGesture(commit) → FinishExtensionGroup
```

[`BeginParameterGesture`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ParameterGesture.cs#L13) 使用扩展事务共用的独占位置。[`PreviewParameter`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ParameterGesture.cs#L20) 接受静态参数。第一次写入用调用方的图，后续会重新读取，因为上一次预览可能改变了修订号。中途换插口会被拒绝。有关键帧的参数要走带时间信息的路径。

[`EndParameterGesture`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ParameterGesture.cs#L35) 关闭编辑组。分别测试提交和取消，观察一次撤销的结果，再重新打开项目。也要测拖动期间关闭文档，释放逻辑以 false 结束手势。自动保存不应把滑块中间位置逐个暴露为独立编辑。

## 插件没有明显效果时

依次检查发现、实例创建、是否接通输出、启用状态、参数元素和时间，再在同一帧对比不同渲染后端。[`OpenFxRender.Scope`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Viewer.cs#L188) 包围原生预览调用。效果目录有条目只能证明发现成功。用内置效果作对照，记录 ID 和状态，避免把注册字段写进跟踪日志。

---

[← 04 · 播放时钟、队列与帧的所有权](04-playback.md) · [06 · 崩溃恢复、项目库与导出 →](06-storage.md)
