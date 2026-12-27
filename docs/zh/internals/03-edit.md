# 03 · 一次分割、编辑组与撤销

[English](../../internals/03-edit.md) · [目录](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## 实验条件与单位

用一条 30000/1001 fps 的临时序列。在 V1 和 A1 放置跨过第 30 帧的联动片段，在 S1 放一条覆盖第 20 到 39 帧的字幕。三轨都设为目标，停在第 30 帧。切点是 30 × 1001 / 30000 = 1.001 秒，在 48 kHz 下对应第 48048 个采样。若先把帧率舍入成 30，切点会偏 48 个采样。

```text
Ctrl+K → Workspace.SplitTargets → TimelineView.SplitSelection
       → Workspace.Change → ProjectDocument.Split → ProjectDocument.Change
       → EditorSession.SplitTargets
           ├─ captions → SplitAt → ReplaceCaptions
           └─ blocks   → SplitSelected → RunEdit → Native.editor_edit
       ← Edited → refresh → Seek
```

## 顺着调用栈向下读

* [`Ctrl+K`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L1359) 要求命令可用，也要查看上面的文本焦点判断。[`SplitTargets`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/TrackControls.cs#L143) 仅在序列查看器活动时读取播放时钟，否则使用查看器位置。素材查看器的播放不应移动切点。
* [`SplitSelection`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/TrackControls.cs#L40) 把命中结果转换回**轨道 ID**，再加入符合条件的字幕轨。[`Spans`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Timeline.cs#L17) 用 Int128 交叉相乘比较有理数。两边都是严格不等式，在已有边缘切一刀不会产生零长度子片段。
* [`Workspace.Change`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L888) 提交待处理表单、停止播放并结束叠加操作。[`ProjectDocument.Change`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L266) 管理文档状态。同名方法对应两层调用栈。`BeginChange` 在调用命令**之前**递增 Revision、标脏并使日志缓存失效。这里仅正常返回才触发 `Edited`。修订号表示旧状态可能失效，不能用来统计成功分割的次数。
* [`EditorSession.SplitTargets`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Timeline.cs#L240) 重新读取轨道，解析出**块 ID**。字幕模型需要轨道索引，因此要转换字幕轨 ID。字幕有变化时，替换字幕和联动分割共用编辑组。否则直接走原生分割。仅切字幕时可能完全不会进入原生片段分割命令。
* [`SplitSelected`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Timeline.cs#L265) 固定 ID 数组，传入长度和 `in_ts`。[`RunEdit`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/EditCommands.cs#L65) 根据操作选择 UTF-8 字段，将非零状态转成 `EditException`。指针只在 fixed 作用域内借用。要跟进 Rust，去引擎搜操作 24 对应的 `SplitClipsPreservingLinks`。

## 正反两个方向验证

分割后检查图。分别核对左右两组链接、右段的源入点和字幕边界。撤销一次，三轨应一起还原。重做，再锁住 A1，在另一处内部切开。比较界面传出的轨道集合和最终 ID 数组。再找一个没有字幕跨越的已有切点重试，预期没有新片段。

[`HistoryStep`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/JournalHistory.cs#L19) 优先使用原生撤销或重做。不可用时可以请求回放项目库版本。[`EditException`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L897) 分支刷新状态后再向上抛出错误。原生错误可能在提交之后返回，决定是否重试之前要检查刷新后的图。

---

[← 02 · 读懂用 C# 搭建的界面](02-ui.md) · [04 · 播放时钟、队列与帧的所有权 →](04-playback.md)
