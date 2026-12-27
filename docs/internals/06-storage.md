# 06 · Recovery, project libraries and export

[中文](../zh/internals/06-storage.md) · [Contents](README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

## Which version did we save?

When investigating a lost edit, capture four values. Document Revision invalidates local views. EditHistory.Position counts native history steps. The recovery journal has a checkpoint time and ID. The project library has a UUID and committed sequence number. They advance at different rates. Undo itself changes the document and can trigger another library write.

```text
BeginChange → dirty + journal.Invalidate
      edit → Edited → QueueEdit → LibraryCheckpoint → bytes
                                      ↓
           pendingCommit(n-1) → CommitLive(n) → ApplyRow → AcknowledgeLibrarySave(n)
```

[`Checkpoint`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/RecoveryJournal.cs#L65) drains notifications and checks the undo position. A periodic tick respects the interval and tries to capture without forcing a snapshot. A forced checkpoint skips the interval but still requires pending work. [`LibraryCheckpoint`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L431) can capture directly if the journal has no new bytes. A recovery file alone says nothing about a successful database commit.

[`Edited subscription`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/LibraryAutosave.cs#L111) attaches the writer. [`QueueEdit`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/LibraryAutosave.cs#L144) suppresses duplicate revisions and captures each image before chaining writes. If history did not advance by exactly one step, inspect the branch that clears native history. It avoids applying a command from a different graph after jumping across a non-command edit.

**Race to reproduce.** Pause at [`CommitLive`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/LibraryAutosave.cs#L183) for revision 7. Complete edit 8 while write 7 is outstanding. After 7 returns, the library revision can advance, but [`AcknowledgeLibrarySave`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L446) must keep 8 dirty. The writer session check also excludes callbacks from a retired session. On uncertain failure Oak detaches and offers saving a copy. Replaying a failed IPC request could duplicate a completed transaction.

## Collaboration and files

[`RemoteLibrary`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/RemoteLibraryService.cs#L24) carries the direct database connection returned by the management service. Login, database connection and [`WriterLease`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/LibraryWriter.cs#L10) are separate stages. Successful authentication does not imply write ownership. Inspect acquire, renew and release with a disposable library. For a busy project record the owner and remaining time, never the password or connection string.

Follow [`Pick`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L1101) for file operations. Compare live save with [`SaveCore`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Application/ProjectDocument.cs#L460). An OVE snapshot describes editable state. Timeline interchange represents a transfer to another application. Media export evaluates that state into samples and frames. Check which output the user expected before tracing a missing effect. See [storage](../project-storage.md).

## Why an export can differ from the current viewer

[`Enqueue`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/ExportQueue.cs#L11) checks duplicate destinations and capacity before calling freeze on the owner thread. [`project_deep_copy`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Export.cs#L88) freezes the project at queue time. Subsequent edits do not rewrite that snapshot. The worker owns it through cancellation, waits for the start signal and acquires the OFX lease. [`Encode`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Export.cs#L135) selects the native task and polls progress.

[`WriteExport`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Quercus.NET/Export.cs#L106) stages output under the destination parent. A nonempty file must still pass publication. Test cancellation with an existing disposable target and compare its contents, temporary directories and queue status separately. Successful encoding alone does not guarantee publication.

---

[← 05 · Graph, stack and parameter transactions](05-effects.md) · [07 · From conversation to an undoable tool call →](07-assistant.md)
