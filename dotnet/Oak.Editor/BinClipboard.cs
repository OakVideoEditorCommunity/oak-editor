using Avalonia.Input;
using Avalonia.Controls;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private sealed record BinTransfer(ProjectDocument Document, ulong[] Ids, EditorSession.BinCopy[]? Copies = null, string[]? Scenes = null, bool Duplicate = false);
    private BinTransfer? binClipboard;
    private static readonly DataFormat<BinTransfer> BinFormat = DataFormat.CreateInProcessFormat<BinTransfer>("oak-bin");

    private ulong[] SelectedEntries() => folderButtons.Keys.Where(folderSelection.Contains)
        .Concat(mediaButtons.Keys.Where(mediaSelection.Contains)).ToArray();

    private ulong[] SelectionIds() => SelectedEntries().Concat(selectedSequences).Distinct().ToArray();

    private void CopyBinSelection(bool cut)
    {
        var ids = SelectionIds();
        if (selectedScenes.Count == 0) { CopyBin(ids, cut); return; }
        binClipboard = null;
        if (!cut && selectedSequences.Count > 0)
            throw new InvalidOperationException(Local("无法复制序列。请剪切移动或取消选择序列。", "Cannot copy sequences. Cut to move or deselect sequences."));
        binClipboard = new(document, ids, cut || ids.Length == 0 ? null : document.CopyBin(ids),
            selectedScenes.ToArray(), !cut);
    }

    private void CopyBin(ulong[] ids, bool cut)
    {
        if (ids.Length == 0) return;
        if (cut)
        {
            // Cut is deferred until paste so references and timeline edits survive a move.
            binClipboard = new(document, ids);
            return;
        }
        binClipboard = null;
        try { binClipboard = new(document, ids, document.CopyBin(ids)); }
        catch (NotSupportedException)
        {
            throw new InvalidOperationException(Labels.Translate("ui.ProjectBin.copy_media_only", "Only folders and media can be copied. Move sequences instead."));
        }
    }

    private void PasteBin(ulong? destination)
    {
        if (binClipboard is not { } data || data.Document != document) return;
        if (data.Scenes is { } scenes)
        {
            if (data.Ids.Length == 0)
                Change(() => document.MoveCompositions(scenes, destination, data.Duplicate));
            else
                Change(() => document.TransferMixedBin(data.Ids, data.Copies, scenes, destination));
            if (!data.Duplicate) binClipboard = null;
        }
        else if (data.Copies is { } copies)
            Change(() => document.PasteBin(copies, destination));
        else if (CanMoveBin(data.Ids, destination))
        {
            Change(() => document.EditBin(data.Ids, destination));
            binClipboard = null;
        }
        mediaScroll.Focus();
    }

    private MenuItem CopyBinMenu(ulong id) => Item(Labels.Translate("menu.edit.copy", "Copy"), () => CopyBinSelection(false));
    private MenuItem CutBinMenu(ulong id) => Item(Labels.Translate("menu.edit.cut", "Cut"), () => CopyBinSelection(true));
    private MenuItem PasteBinMenu(ulong? folder) => Item(Labels.Translate("menu.edit.paste", "Paste"), () => PasteBin(folder));

    // Follow ancestors rather than traversing the entire subtree on every drag-over.
    private bool CanMoveBin(ulong[] ids, ulong? destination)
    {
        for (var current = destination; current is ulong id;)
        {
            if (ids.Contains(id)) return false;
            current = entries.First(item => item.Id == id).Parent;
        }
        return ids.Length > 0 && entries.Any(item => item.Parent != destination && ids.Contains(item.Id));
    }

    private void BinDropTarget(Control target, Func<ulong?> destination)
    {
        void Handle(DragEventArgs e, bool drop)
        {
            if (e.DataTransfer.Contains(DataFormat.File))
            {
                var id = destination();
                ExternalFiles(e, drop, destination: bins.Items.OfType<Folder>().Single(f => f.Id == id));
                return;
            }
            if (e.DataTransfer.TryGetValue(SceneFormat) is { } scene)
            {
                var targetFolder = destination();
                bool accept = !picking && scene.Document == document &&
                    binScenes.Any(s => scene.Keys.Contains(s.Key) && s.Parent != targetFolder);
                e.Handled = true;
                e.DragEffects = accept ? DragDropEffects.Move : DragDropEffects.None;
                if (drop && accept) Try(() => Change(() => document.MoveCompositions(scene.Keys,targetFolder)));
                return;
            }
            var data = e.DataTransfer.TryGetValue(BinFormat)
                ?? e.DataTransfer.TryGetValue(MediaFormat)?.Transfer;
            if (e.DataTransfer.TryGetValue(SequenceFormat) is { } seq && seq.Owner == this)
                data = new(seq.Document, [seq.SourceId]);
            if (data == null) return;
            var folder = destination();
            bool valid = !picking && data.Document == document && CanMoveBin(data.Ids, folder);
            e.Handled = true;
            e.DragEffects = valid ? DragDropEffects.Move : DragDropEffects.None;
            if (drop && valid) Try(() => Change(() => document.EditBin(data.Ids, folder)));
        }
        DragDrop.SetAllowDrop(target, true);
        DragDrop.AddDragOverHandler(target, (_, e) => Handle(e, false));
        DragDrop.AddDropHandler(target, (_, e) => Handle(e, true));
    }
}
