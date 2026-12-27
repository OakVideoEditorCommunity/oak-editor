# 07 · 从会话到可撤销的工具调用

[English](../../internals/07-assistant.md) · [目录](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## 四种值得对照的记录

把可见对话、存储的轮次、发给模型的消息数组和实际项目图放在一起比较。工具名称重启后仍可能可见，但下次请求未必带有当时的完整载荷。回答中断前编辑也可能已经完成。实际改了什么以项目图为准。

```text
RunAssistantQueueAsync → RunAssistantOnceAsync → AskAsync
  history + environment + allowed tools → CompleteAsync
    text delta → panel
    tool_calls → validate → read / write → result → next model request
```

[`RunAssistantQueueAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/AssistantPanel.cs#L849) 等待恢复完成，启动前复查会话范围、代次和取消状态。在 [`TypeAnswer`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/AssistantPanel.cs#L1101) 检查传入的回调。[`PrependConversation`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AssistantConversation.cs#L16) 倒序遍历并在头部插入，保持用户与助手的先后关系。历史工具转换为文本，未完成轮次另有标记。

[`AskAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Assistant.cs#L152) 组装上下文并选择工具集。工具缺失时先对照自主剪辑注册和其他分支。[`CompleteAsync`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AssistantStream.cs#L114) 处理传输。单次增量可能只有片段，应在组装后查看完整工具参数。诊断输出应避开密钥、提示词、路径和图片字节。

## 无需付费请求也能读懂 clip_trim

对照 [`Call`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AutonomousTools.cs#L70) 与 [`clip_trim`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/AutonomousClips.cs#L42)。假设一张静帧在 25 fps 序列占据 `[2, 5)` 秒，现要改到 8 秒结束。没有相邻片段阻挡时，请求的排他结束边是第 200 帧，目标长度 150 帧。clip ID 属于时间线实例，不能填项目面板素材 ID。

1. 检查活动上下文，解析注册的参数模式，区分读写。写操作进入 apply 回调后还要复查上下文。
2. 只提供一条边。工具先规划联动修剪，把秒转为帧，检查可行范围，跳过未变的值。[`Trim`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L179) 通过文档应用计划。返回结果标识受影响片段。
3. 对照文档修订号与原生历史。抛出异常时若状态已经改变，写入结果会被标为不确定。只在合适时重试模型请求。不能因为解说中断就重复执行编辑。

[`ContextRejected`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Assistant.cs#L406) 在尚未输出且压缩成功时允许最多三次压缩。[`NotifyChange`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/Assistant.cs#L416) 可以舍弃依据旧状态产生的回复文本再继续。两者都不会撤销此前的工具写入。分别测试上下文被拒、工具执行后取消、等待回答时手工编辑时间线。

---

[← 06 · 崩溃恢复、项目库与导出](06-storage.md) · [08 · 移动、修剪、字幕与多机位 →](08-timeline.md)
