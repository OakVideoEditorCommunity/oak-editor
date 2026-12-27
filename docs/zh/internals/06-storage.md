# 06 · 崩溃恢复、项目库与导出

[English](../../internals/06-storage.md) · [目录](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## 究竟保存了哪个版本？

排查编辑丢失时记录四组值。文档 Revision 让本地旧视图失效。EditHistory.Position 表示原生历史位置。恢复日志有检查点时间和 ID。项目库有 UUID 和已提交的版本序号。它们推进的速度各不相同。撤销本身也改变文档，可能再产生一次项目库写入。

```text
BeginChange → dirty + journal.Invalidate
      edit → Edited → QueueEdit → LibraryCheckpoint → bytes
                                      ↓
           pendingCommit(n-1) → CommitLive(n) → ApplyRow → AcknowledgeLibrarySave(n)
```

[`Checkpoint`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/RecoveryJournal.cs#L65) 读完通知并检查撤销位置。周期性检查遵守间隔，尝试取得快照。强制检查跳过间隔，但仍要求有待处理工作。日志没有新字节时，[`LibraryCheckpoint`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L431) 可以直接抓取。磁盘存在恢复文件不能证明数据库已提交。

[`Edited subscription`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/LibraryAutosave.cs#L111) 把写入端接上文档。[`QueueEdit`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/LibraryAutosave.cs#L144) 排除重复修订，在串接异步写入之前捕获每份镜像。如果历史没有恰好前进一步，留意清空原生历史的分支。这样跨过未产生原生命令的编辑后，就不会在另一张图上执行旧命令。

**竞态推演。** 让修订 7 的 [`CommitLive`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/LibraryAutosave.cs#L183) 等待数据库返回，其间完成编辑 8。7 返回时库版本可以推进，[`AcknowledgeLibrarySave`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L446) 仍须让 8 保持脏状态。写入会话检查也会排除已退出会话的回调。结果不确定时 Oak 脱离库并提示另存副本。直接重放失败的 IPC 请求可能重复提交。

## 协作和文件

[`RemoteLibrary`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/RemoteLibraryService.cs#L24) 承载管理服务返回的直连数据库信息。登录管理服务、连接数据库、获得 [`WriterLease`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/LibraryWriter.cs#L10) 是三个阶段。认证成功不代表已经获得写权限。用临时库观察获取、续租和释放。项目忙时记录持有人和剩余时间，避免记录密码和连接串。

文件操作从 [`Pick`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L1101) 开始，对照在线保存和 [`SaveCore`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L460)。OVE 快照描述可编辑状态。时间线交换用于把剪辑结构传给其他应用。媒体导出把状态求值成采样和画面。排查效果丢失前先确认用户期待哪种产物。另见[存储说明](../project-storage.md)。

## 为什么导出可能与当前查看器不同

[`Enqueue`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ExportQueue.cs#L11) 检查重复路径和容量，再在所有者线程调用 freeze。[`project_deep_copy`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Export.cs#L88) 在入队时冻结项目。后续编辑不会改写该快照。工作线程在取消路径上也负责释放它，等待启动信号并获取 OFX 租约。[`Encode`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Export.cs#L135) 选择原生任务并轮询进度。

[`WriteExport`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Export.cs#L106) 在目标父目录下暂存输出。文件非空后仍要完成发布。用已存在的临时目标测试取消，分别核对原文件内容、临时目录和队列状态。编码成功并不能保证发布成功。

---

[← 05 · 节点图、效果栈与参数事务](05-effects.md) · [07 · 从会话到可撤销的工具调用 →](07-assistant.md)
