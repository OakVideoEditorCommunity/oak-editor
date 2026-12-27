# Oak internals · A reader’s handbook

[中文](../zh/internals/README.md) · [oak-editor 24697601a](https://github.com/OakVideoEditorCommunity/oak-editor/tree/24697601ad5c4bf8a28b67146fe4747d84f530e6)

**Start at [`App.Main`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L69).** Open `Oak.sln`, search for `Program.cs` and verify the full path `dotnet/Oak.Editor/Program.cs`. Go next to [`Workspace()`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Program.cs#L360) and [`BuildLayout`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/Panels.cs#L543). These three stops take you from the process to the controls you see on screen. The application constructs Avalonia controls in C#. There is no main window XAML file to locate.

## Reading routes

- [01 · From executable to active document](01-startup.md)
- [02 · Reading a code-built interface](02-ui.md)
- [03 · A cut, an edit group and undo](03-edit.md)
- [04 · Playback clocks, queues and frame ownership](04-playback.md)
- [05 · Graph, stack and parameter transactions](05-effects.md)
- [06 · Recovery, project libraries and export](06-storage.md)
- [07 · From conversation to an undoable tool call](07-assistant.md)
- [08 · Moving, trimming, captions and multicam](08-timeline.md)

For a first pass read 01–03, pausing at the cut example. If the frame is wrong, read 05 before 04 to check what the graph requests. If the frame is right but late, start with 04. For work lost after reopening, compare 03 and 06. For a disagreement between tools and manual editing, compare 07 and 08.

## Dependency direction and data ownership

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

| Question | Owner | Watch |
| --- | --- | --- |
| Which panel and sequence are visible? | Workspace | selection, selected, transport.Active |
| Can an old result still be used? | ProjectDocument + requester | Revision, cancellation, request identity |
| What exactly does this gesture affect? | EditorSession, ClipMove, ClipTrim | IDs, links, rational bounds |
| Why does the picture differ after a save? | Graph, journal, library writer | live edges, snapshot, acknowledged version |

The dependency arrows point down. Events and results travel back up. During a trace, write down which object owns each value and which callback may replace it. `partial` files share fields, so a directory listing is a poor substitute for Find Usages.

## Reproducible reading environment

Source links pin the editor implementation to the revision above. Solution instructions include the [submodule update](https://github.com/OakVideoEditorCommunity/oak-editor/commit/3fc4a993b14b6627afbd7cc5cdbf2f6e0cfc5ee9). When following another branch search for the symbols, then check the engine gitlink. Oak's [pinned preview entry](https://github.com/OakVideoEditorCommunity/quercus-engine/blob/909d6f72f12634bcb39b480641a2a093f56a910b/crates/quercus-engine/src/render.rs#L432) differs from the newer task interface. Never infer binary compatibility from matching filenames.

```sh
git ls-tree HEAD quercus-engine third_party/Avalonia
rg -n 'partial class Workspace' dotnet/Oak.Editor
rg -n 'SplitClipsPreservingLinks|editor_edit\(' dotnet/Quercus.NET
dotnet test dotnet/Oak.UnitTests
```

Use Oak.UnitTests to check pure policies and calculations. [`SDK verification`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.SdkTests/verify.sh#L8) compares generated bindings and C layouts against the actual SDK. [`Workspace.Verify`](https://github.com/OakVideoEditorCommunity/oak-editor/blob/24697601ad5c4bf8a28b67146fe4747d84f530e6/dotnet/Oak.Editor/WorkspaceChecks.cs#L649) exercises the UI through smoke scenarios. Run these against disposable data. Passing the managed tests alone cannot validate the native graphics driver, a real plug-in or a live database.
