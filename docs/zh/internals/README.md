# Oak 源码阅读手册

[English](../../internals/README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

**第一站是 [`App.Main`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L69)。** 打开 `Oak.sln`，连按两次 Shift 搜 `Program.cs`，确认完整路径为 `dotnet/Oak.Editor/Program.cs`。再跳到 [`Workspace()`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L360) 和 [`BuildLayout`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Panels.cs#L543)。这三个位置把进程入口和屏幕上的控件串起来了。应用直接用 C# 构建 Avalonia 控件，不需要找主窗口 XAML 文件。

## 阅读路线

- [01 · 从可执行文件到活动文档](01-startup.md)
- [02 · 读懂用 C# 搭建的界面](02-ui.md)
- [03 · 一次分割、编辑组与撤销](03-edit.md)
- [04 · 播放时钟、队列与帧的所有权](04-playback.md)
- [05 · 节点图、效果栈与参数事务](05-effects.md)
- [06 · 崩溃恢复、项目库与导出](06-storage.md)
- [07 · 从会话到可撤销的工具调用](07-assistant.md)
- [08 · 移动、修剪、字幕与多机位](08-timeline.md)

初读建议走完 01 至 03，在分割示例处实际停下来调试。画面内容不对时先看 05，弄清图要求画什么，再看 04。内容正确但画面迟到时直接读 04。重开后修改丢失时对照 03 和 06。工具与手工编辑行为不同时，对照 07 和 08。

## 依赖方向与数据归属

```text
Oak.sln
  Oak.Desktop  ─┐
  Oak.Editor   ─┴─ shared Workspace sources
       │                 ↓
       │          Oak.Application  (ProjectDocument, policies, recovery, Assistant)
       │                 ↓
       └─────────── Quercus.NET    (EditorSession, typed snapshots, Native.g.cs)
                         ↓ C ABI
                   libquercus_engine → project graph, render, codec, storage
```

| 问题 | 负责层 | 观察量 |
| --- | --- | --- |
| 哪个面板和序列可见？ | Workspace | selection、selected、transport.Active |
| 老请求的结果还能用吗？ | ProjectDocument 与请求方 | Revision、取消状态、请求身份 |
| 手势具体影响哪些对象？ | EditorSession、ClipMove、ClipTrim | ID、链接、有理时间边界 |
| 为什么保存后画面不同？ | 节点图、日志、项目库写入端 | 实时连接、快照、已确认版本 |

依赖箭头向下，事件与结果向上。跟踪时写下每个值归谁、哪个回调可以替换它。`partial` 文件共享字段，所以看目录之后还要查找用法。

## 可复现的阅读环境

源码链接固定到页首的编辑器实现。解决方案步骤包含后来的[子模块更新](https://github.com/OakVideoEditorCommunity/oak-editor/commit/3fc4a993b14b6627afbd7cc5cdbf2f6e0cfc5ee9)。读其他分支时按符号搜索，再核对引擎子模块提交。Oak [固定的预览入口](https://github.com/OakVideoEditorCommunity/quercus-engine/blob/909d6f72f12634bcb39b480641a2a093f56a910b/crates/quercus-engine/src/render.rs#L432) 与较新的任务接口不同。仅凭库文件名无法确认二进制兼容性。

```sh
git ls-tree HEAD quercus-engine third_party/Avalonia
rg -n 'partial class Workspace' dotnet/Oak.Editor
rg -n 'SplitClipsPreservingLinks|editor_edit\(' dotnet/Quercus.NET
dotnet test dotnet/Oak.UnitTests
```

用 Oak.UnitTests 检查策略和计算。[`SDK verification`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.SdkTests/verify.sh#L8) 对照真实 SDK 比较生成绑定和 C 布局。[`Workspace.Verify`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/WorkspaceChecks.cs#L649) 用冒烟场景操作界面。请使用临时数据。仅通过托管测试无法证明原生显卡驱动、实际插件或在线数据库工作正常。
