using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // Bind commands to this snapshot and file identity, not to the same row
    // number in a library selected after a modal prompt has opened.
    /// <summary>Build actions for the current library entry.</summary>
    private ContextMenu LibraryMenu(Button button, LibraryTarget target, LibraryEntry entry, LibrarySnapshot? snapshot = null, int index = -1)
    {
        // Resolve the row targeted by this menu.
        bool Current() => projects.Children.Contains(button) && library == snapshot && targetLibrary == target && document == null && !picking;
        // Translate a row action label.
        string Label(string key, string fallback) => Labels.Translate("manager." + key, fallback);
        // Prompt for a replacement project name.
        void Rename()
        {
            if (!Current()) return;
            AskValue(Label("rename.title", "Rename project"), entry.Name, name =>
            {
                if (Current() && entry.Name != name)
                    opening = WriteLibrary(target.Path, "rename", entry.Uuid, name: name, expected: entry.Name);
            });
        }
        // Confirm deletion for the selected library entry.
        async Task ConfirmDelete()
        {
            if (!Current()) return;
            // Pin the exact version before showing the prompt. Another
            // workstation can save and release its lease during confirmation.
            LibraryRevision confirmed;
            picking = true;
            menu.IsEnabled = shellBody.IsEnabled = false;
            try
            {
                confirmed = snapshot != null ? await Task.Run(() => snapshot.Revision(index)) :
                    await RemoteRead(target, "head", entry.Uuid, r => new LibraryRevision(entry.Uuid, r.ReadInt64(), r.ReadInt64()));
            }
            catch (Exception error) { status.Text = error.Message; return; }
            finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
            if (!Current() || windowClosed) return;
            var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true, IsDefault = true };
            var remove = new Button { Content = Label("delete", "Delete") };
            var prompt = new Oak.Views.RemoveLibraryView { DataContext = new Oak.Views.DialogHeading(Label("delete.title", "Delete project")) };
            prompt.Message3.Text = Label("delete.confirm",
                            "Delete “{name}” from the library? This cannot be undone.").Replace("{name}", entry.Name);
            prompt.Message4.Text = SafeLibraryDisplay(target.Path);
            prompt.Fields.Children.Insert(2, Row(cancel, remove));
            cancel.Click += (_, _) => prompt.Close();
            remove.Click += (_, _) =>
            {
                prompt.Close();
                if (Current()) opening = WriteLibrary(target.Path, "delete", entry.Uuid, expected: entry.Name, confirmed: confirmed);
            };
            _ = prompt.ShowDialog(this);
            cancel.Focus();
        }
        var actions = new ContextMenu { Items = {
            Item(Label("duplicate", Labels.Translate("ui.LibraryMenu.duplicate_in_this_library", "Duplicate in this library")), () =>
            {
                if (Current()) opening = WriteLibrary(target.Path, "duplicate", entry.Uuid);
            }),
            Item(Label("rename", "Rename…"), Rename),
            Item(Label("export", "Export…"), () =>
            {
                if (Current()) opening = ExportLibraryRow(snapshot, index, target, entry);
            }),
            Item(Label("delete", "Delete"), () => opening = ConfirmDelete()),
            Item(Label("lease.copy", Labels.Translate("ui.LibraryMenu.open_independent_copy", "Open independent copy")), () =>
            {
                if (Current()) opening = snapshot == null ? OpenRemote(target, entry, false) : OpenEntry(snapshot, index);
            }),
            Item(Label("details", Labels.Translate("ui.LibraryMenu.show_project_details", "Show project details")), () =>
            {
                if (Current()) opening = ShowDetails(snapshot, index, target, entry, button);
            }) } };
        foreach (int action in new[] { DuplicateProjectAction, RenameProjectAction, DeleteProjectAction })
            ((MenuItem)actions.Items[action]!).Tag = action;
        return actions;
    }

    // Deriving stats can replay the project journal. Do this only for a
    // requested row, off the UI thread and while its snapshot is pinned.
    /// <summary>Show stored project metadata.</summary>
    private async Task ShowDetails(LibrarySnapshot? snapshot, int index, LibraryTarget target, LibraryEntry row, Button button)
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        var previous = status.Text;
        status.Text = Labels.Translate("ui.LibraryMenu.reading_project_details", "Reading project details…");
        try
        {
            var info = snapshot != null ? await Task.Run(() => snapshot.Details(index))
                : await RemoteRead(target, "details", row.Uuid, r =>
                    new LibraryDetails(r.ReadInt64(), r.ReadInt64(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
            // Align one field in the details view.
            string Column(string key, string fallback) => Labels.Translate("manager.col." + key, fallback);
            long seconds = Math.Max(0, info.DurationMilliseconds) / 1000;
            string duration = $"{seconds / 3600:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}";
            var summary =
                $"{Column("duration", "Duration")}  {duration}\n" +
                $"{Column("tracks", "Tracks")}  {info.Tracks}    {Column("clips", "Clips")}  {info.Clips}    " +
                $"{Column("footage", "Footage")}  {info.Footage}";
            var item = projectRows.Single(r => r.Button == button);
            item.Summary = summary;
            RenderProject(item);
            status.Text = previous;
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    /// <summary>Export a library entry to a standalone file.</summary>
    private async Task ExportLibraryRow(LibrarySnapshot? snapshot, int index, LibraryTarget target, LibraryEntry entry)
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            var path = await chooseFile(Operation.Save);
            if (path == null) return;
            if (!Path.GetExtension(path).Equals(".ove", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Labels.ExportProject + " (.ove)");
            var replacement = await ConfirmExportReplacement(path);
            // Both library writers require a fresh file. Publish their completed
            // output beside the destination only after rechecking the approval.
            string staged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".oak-{Guid.NewGuid():N}.ove");
            try
            {
                if (snapshot != null) await Task.Run(() => snapshot.ExportProject(index, staged));
                else await ApplyRow(target, "export", entry.Uuid, null, staged, null);
                if (new FileInfo(staged).Length == 0) throw new IOException(Labels.NoData);
                ExportReplacement.Publish(staged, path, replacement, CancellationToken.None);
            }
            finally { File.Delete(staged); }
            status.Text = $"{Labels.Saved}   {path}";
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }
}
