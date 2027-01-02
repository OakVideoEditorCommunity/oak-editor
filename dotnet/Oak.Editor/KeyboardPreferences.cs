using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Oak.Application;

internal sealed partial class Workspace
{
    // Work on a private copy until Apply. The original file may also contain
    // commands from a newer or older Rust version that we cannot execute.
    /// <summary>Edit bindings without applying them until preferences are confirmed.</summary>
    private (TabItem Tab, Action<string> Stage, Action Apply) KeyboardPreferences()
    {
        // Localize a shortcut editor label.
        string T(string key, string fallback) => Labels.Translate("preferences.keyboard." + key, fallback);
        var draft = ShortcutFile.Parse(shortcutFile.ToString());
        var search = new TextBox { PlaceholderText = T("search", "Search commands"), Tag = "key-search" };
        var list = new ListBox { Height = 200, Tag = "key-list" };
        var note = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var capture = new Button { Tag = "key-record", MinWidth = 130 };
        var clear = new Button { Tag = "key-clear", Content = T("unbound", "Unbind") };
        var reset = new Button { Tag = "key-reset", Content = T("reset_selected", "Reset") };
        var all = new Button { Tag = "key-defaults", Content = T("reset_all", "Reset all") };
        var import = new Button { Tag = "key-import", Content = T("import", "Import…") };
        var export = new Button { Tag = "key-export", Content = T("export", "Export…") };
        var premiere = new Button { Tag = "key-premiere", Content = T("premiere", "Premiere Pro preset") };
        var resolve = new Button { Tag = "key-resolve", Content = T("import_resolve", "Import Resolve (.txt)…") };
        bool recording = false;

        // Describe the keys currently assigned to a command.
        string[] Keys(Shortcuts.Entry entry) => draft[entry.Id] is string value ? [value] : entry.Keys;
        // Reflect selection in the key editor.
        void ShowKey()
        {
            recording = false;
            var action = list.SelectedItem as Shortcuts.Entry;
            capture.IsEnabled = clear.IsEnabled = reset.IsEnabled = action != null;
            capture.Content = action == null ? "—" : Keys(action).Length == 0 ? T("unbound", "None") : string.Join(" / ", Keys(action).Select(k =>
                Shortcuts.Parse(k)?.ToString() ?? T("unbound", "None")));
        }
        // Limit the command list to matching entries.
        void Filter()
        {
            string term = search.Text?.Trim() ?? "";
            // Test the command against the current filter.
            bool Matches(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
            list.ItemsSource = Shortcuts.Registry.Where(a => Matches(a.Id) || Matches(a.ToString()) ||
                Keys(a).Any(k => Matches(k) || Matches(Shortcuts.Parse(k)?.ToString() ?? ""))).ToArray();
            list.SelectedIndex = list.ItemCount > 0 ? 0 : -1;
            ShowKey();
        }
        // Update the pending binding after conflict checks.
        void ChangeKey(string? value)
        {
            if (list.SelectedItem is not Shortcuts.Entry action) return;
            note.Text = "";
            var desired = (value == null ? action.Keys : [value]).Select(Shortcuts.Parse).OfType<KeyGesture>().ToArray();
            if (desired.Any(g => Shortcuts.Reserved(action.Id, g)))
            {
                note.Text = Labels.Library;
                ShowKey();
                return;
            }
            foreach (var other in Shortcuts.Registry)
            {
                if (other == action || !Keys(other).Any(k => Shortcuts.Parse(k) is { } parsed && desired.Contains(parsed))) continue;
                draft.Set(other.Id, "");
                note.Text = T("conflict", "Binding moved from {action}").Replace("{action}", other.ToString());
            }
            draft.Set(action.Id, value);
            ShowKey();
        }
        // Confirm replacement before writing a shortcut file.
        async Task<bool> ConfirmOakOverwrite(string path)
        {
            var prompt = new Oak.Views.KeyConflictView { DataContext = new Oak.Views.DialogHeading(T("export_overwrite_title", "Overwrite existing file?")), Tag = "key-export-confirm" };
            var cancel = new Button { Tag = "key-export-cancel", Content = T("cancel", "Cancel"), IsCancel = true };
            var replace = new Button { Tag = "key-export-replace", Content = T("replace", "Overwrite"), IsDefault = true };
            cancel.Click += (_, _) => prompt.Close(false);
            replace.Click += (_, _) => prompt.Close(true);
            prompt.Message2.Text = T("export_overwrite_confirm",
                            "Export Oak shortcuts to {path}? The existing file will be replaced with Oak format.").Replace("{path}", path);
            prompt.Fields.Children.Insert(1, Row(cancel, replace));
            return await prompt.ShowDialog<bool>((Window)TopLevel.GetTopLevel(export)!) && !windowClosed;
        }
        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => ShowKey();
        capture.Click += (_, _) =>
        {
            capture.Focus();
            recording = true;
            capture.Content = T("capturing", "Press keys…");
        };
        capture.LostFocus += (_, _) => ShowKey();
        capture.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            if (e.Key == Key.Escape) ShowKey();
            else if (Shortcuts.Format(e.Key, e.KeyModifiers) is string value) ChangeKey(value);
        }, RoutingStrategies.Tunnel);
        clear.Click += (_, _) => ChangeKey("");
        reset.Click += (_, _) => ChangeKey(null);
        all.Click += (_, _) =>
        {
            foreach (var action in Shortcuts.Registry) draft.Set(action.Id, null);
            note.Text = T("reset_all_done", "Defaults restored");
            Filter();
        };
        import.Click += async (_, _) =>
        {
            try
            {
                var provider = TopLevel.GetTopLevel(import)!.StorageProvider;
                using var file = (await provider.OpenFilePickerAsync(new()
                {
                    AllowMultiple = false,
                    Title = T("import_oak_title", "Import Oak shortcuts")
                })).FirstOrDefault();
                if (file?.TryGetLocalPath() is not string path) return;
                // Refuse files without Oak action IDs so a Resolve export cannot clear custom bindings.
                var parsed = ShortcutFile.Read(path, Shortcuts.Valid);
                if (!parsed.HasHeader && !Shortcuts.Registry.Any(a => parsed[a.Id] != null))
                {
                    note.Text = T("import_not_oak",
                        "No Oak shortcuts found in this file. Use Import Resolve for DaVinci Resolve .txt files.");
                    return;
                }
                _ = Shortcuts.Build(parsed);
                draft = parsed;
                Filter();
                note.Text = T("imported", "Imported");
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        export.Click += async (_, _) =>
        {
            try
            {
                using var file = await TopLevel.GetTopLevel(export)!.StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = T("export_title", "Export Oak shortcuts"),
                    SuggestedFileName = "Oak-shortcuts.txt", ShowOverwritePrompt = false,
                    FileTypeChoices = [new FilePickerFileType(T("export_format", "Oak shortcuts")) { Patterns = ["*.txt"] }]
                });
                if (file?.TryGetLocalPath() is not string path) return;
                bool overwrite = File.Exists(path);
                if (overwrite && !await ConfirmOakOverwrite(path))
                {
                    note.Text = T("export_cancelled", "Export cancelled.");
                    return;
                }
                draft.Save(path, overwrite, export: true);
                note.Text = T("exported", "Exported");
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        premiere.Click += (_, _) =>
        {
            try
            {
                draft = Shortcuts.Premiere(draft);
                Filter();
                note.Text = T("premiere_applied", "Premiere Pro preset applied.");
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        resolve.Click += async (_, _) =>
        {
            try
            {
                var provider = TopLevel.GetTopLevel(resolve)!.StorageProvider;
                using var file = (await provider.OpenFilePickerAsync(new()
                {
                    AllowMultiple = false,
                    Title = T("resolve_picker", "Import DaVinci Resolve keyboard (.txt)"),
                    FileTypeFilter = [new FilePickerFileType(T("resolve_file_type", "DaVinci Resolve keyboard (.txt)")) { Patterns = ["*.txt"] }]
                })).FirstOrDefault();
                if (file?.TryGetLocalPath() is not string path) return;
                var updates = ResolveShortcuts.Read(path, out int ignored).ToArray();
                var merged = Shortcuts.MergeBindings(draft, updates, out int skipped);
                int matched = updates.Length - skipped;
                // An unmatched import must leave the current bindings untouched.
                if (matched > 0)
                {
                    draft = merged;
                    Filter();
                }
                note.Text = T("resolve_imported", "Imported {ok} shortcuts; {unsupported} unsupported.")
                    .Replace("{ok}", matched.ToString())
                    .Replace("{unsupported}", (ignored + skipped).ToString());
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        Filter();
        var actions = new WrapPanel { Children = { import, export, premiere, resolve, all } };
        var tab = new TabItem { Header = Labels.Translate("preferences.section.keyboard", Local("键盘", "Keyboard")),
            Content = new StackPanel { Spacing = 7, Margin = new Thickness(12),
                Children = { search, list, Row(capture, clear, reset), actions, note } } };
        return (tab, folder =>
        {
            _ = Shortcuts.Build(draft);
            if (draft.ToString() != shortcutFile.ToString()) draft.Save(Path.Combine(folder,Path.GetFileName(ShortcutPath)),true);
        }, () => SetShortcuts(draft));
    }
}
