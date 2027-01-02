using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Prompt for a folder under the current bin.</summary>
    private void NewBinFolder()
    {
        var parent = (bins.SelectedItem as Folder)?.Id;
        AskValue(Labels.Translate("ui.MediaBrowser.new_folder", "New folder"), "", name => Change(() => document.NewFolder(name.Trim(), parent)));
    }

    /// <summary>Build parent navigation and the clickable folder path.</summary>
    private Control BuildBinNavigation()
    {
        binParent.Content = "↑";
        binParent.Width = binParent.Height = 28;
        binParent.Padding = new Thickness(0);
        binParent.FontSize = 16;
        binParent.VerticalAlignment = VerticalAlignment.Center;
        BinDropTarget(binParent, () => entries.FirstOrDefault(entry => entry.Id == (bins.SelectedItem as Folder)?.Id)?.Parent);
        binParent.Click += (_, _) => SelectParentBinFolder();
        binPathScroll.Content = binBreadcrumbs;
        Grid.SetColumn(binPathScroll, 1);
        binNavigation.Children.Add(binParent);
        binNavigation.Children.Add(binPathScroll);
        return binNavigation;
    }

    /// <summary>Resolve the displayed folder name including the root.</summary>
    private static string BinDisplayName(EditorSession.BinEntry entry) =>
        string.IsNullOrEmpty(entry.Folder) ? $"#{entry.Id}" : entry.Folder;

    /// <summary>Trace the current folder back through its ancestors.</summary>
    private IReadOnlyList<Folder> BinTrail(ulong? folder)
    {
        var trail = new List<Folder> { new(null, Labels.AllMedia) };
        if (folder == null) return trail;
        var byId = entries.Where(entry => entry.Folder != null).ToDictionary(entry => entry.Id);
        var visited = new HashSet<ulong>();
        var ancestors = new List<Folder>();
        while (folder is ulong id && byId.TryGetValue(id, out var entry) && visited.Add(id))
        {
            ancestors.Add(new Folder(id, BinDisplayName(entry)));
            folder = entry.Parent;
        }
        ancestors.Reverse();
        trail.AddRange(ancestors);
        return trail;
    }

    /// <summary>Style a breadcrumb for the current theme.</summary>
    private static void ApplyBinButtonStyle(Button button)
    {
        button.Background = Brushes.Transparent;
        button.Foreground = Panels.Text;
        button.Resources["ButtonBackground"] = Brushes.Transparent;
        button.Resources["ButtonBackgroundPointerOver"] = Panels.ControlHover;
        button.Resources["ButtonBackgroundPressed"] = Panels.ControlPressed;
        button.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        button.Resources["ButtonForeground"] = Panels.Text;
        button.Resources["ButtonForegroundPointerOver"] = Panels.Text;
        button.Resources["ButtonForegroundPressed"] = Panels.Text;
        button.Resources["ButtonForegroundDisabled"] = Panels.ControlDisabledText;
        button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushDisabled"] = Brushes.Transparent;
    }

    /// <summary>Rebuild the path and parent button for the selected bin.</summary>
    private void DrawBinNavigation(ulong? folder)
    {
        ApplyBinButtonStyle(binParent);
        binParent.IsEnabled = folder != null;
        AutomationProperties.SetName(binParent, Labels.ParentFolder);
        ToolTip.SetTip(binParent, Labels.ParentFolder);
        binBreadcrumbs.Children.Clear();
        var trail = BinTrail(folder);
        for (int i = 0; i < trail.Count; i++)
        {
            var crumb = trail[i];
            if (i > 0)
                binBreadcrumbs.Children.Add(new TextBlock
                {
                    Text = "›", Foreground = Panels.Muted, Margin = new Thickness(3, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            var button = new Button
            {
                Content = crumb.Name,
                Padding = new Thickness(5, 3),
                MinHeight = 28,
                BorderThickness = new Thickness(0),
                FontWeight = i == trail.Count - 1 ? FontWeight.SemiBold : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyBinButtonStyle(button);
            AutomationProperties.SetName(button, crumb.Name);
            ToolTip.SetTip(button, crumb.Name);
            BinDropTarget(button, () => crumb.Id);
            button.Click += (_, _) => SelectBinFolder(crumb.Id);
            binBreadcrumbs.Children.Add(button);
        }
        // Keep the current folder in view after layout, including long nested paths.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => binPathScroll.Offset = new Vector(Math.Max(0, binPathScroll.Extent.Width - binPathScroll.Viewport.Width), 0), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Navigate to a bin by identity.</summary>
    private void SelectBinFolder(ulong? id)
    {
        if ((bins.SelectedItem as Folder)?.Id == id) return;
        bins.SelectedItem = bins.Items.OfType<Folder>().First(folder => folder.Id == id);
        mediaScroll.Focus();
    }

    /// <summary>Navigate one level up unless already at the root.</summary>
    private void SelectParentBinFolder()
    {
        if ((bins.SelectedItem as Folder)?.Id is not ulong id) return;
        SelectBinFolder(entries.FirstOrDefault(entry => entry.Id == id && entry.Folder != null)?.Parent);
    }

    private readonly HashSet<ulong> folderSelection = [];

    private void SelectFolder(ulong id, KeyModifiers modifiers)
    {
        if (folderButtons.TryGetValue(id,out var button)) SelectBinEntry(button,modifiers);
    }

    // Only act on the selection when the context item belongs to it.
    private ulong[] BinTargets(ulong id)
    {
        if (folderSelection.Count == 0 && mediaButtons.ContainsKey(id))
            return BrowserMediaTargets(id, mediaSelection, mediaButtons.Keys);
        return folderSelection.Contains(id) || mediaSelection.Contains(id) ? SelectedEntries() : [id];
    }

    // A folder is a project bin, never a directory on the media volume.
    /// <summary>Render subfolders for the selected view.</summary>
    private void DrawFolders(ulong? parent, string query)
    {
        foreach (var item in entries.Where(e => e.Folder != null && e.Parent == parent &&
            e.Folder.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            // Enter the folder chosen in the browser.
            void OpenFolder() => SelectBinFolder(item.Id);
            var symbol = FolderSymbol();
            var modifiers = KeyModifiers.None;
            var button = MediaEntry(item.Folder!, symbol, Labels.Translate("ui.ProjectBin.folder", "Folder"),
                () => SelectFolder(item.Id, modifiers));
            button.AddHandler(PointerPressedEvent, (_, e) =>
            {
                modifiers = e.KeyModifiers;
                if (e.GetCurrentPoint(button).Properties.IsRightButtonPressed && !folderSelection.Contains(item.Id))
                    SelectFolder(item.Id, KeyModifiers.None);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            button.KeyDown += (_, e) => modifiers = e.KeyModifiers;
            WireMediaActivation(button, OpenFolder);
            WireDrag(button, () =>
            {
                if (!folderSelection.Contains(item.Id)) SelectFolder(item.Id, modifiers);
                return DataTransferItem.Create(BinFormat, new BinTransfer(document, BinTargets(item.Id)));
            }, DragDropEffects.Move);
            BinDropTarget(button, () => item.Id);
            button.ContextMenu = new ContextMenu { Items = {
                Item(Local("重命名", "Rename"), () => RenameBinItem(item.Id)),
                Item(Local("重定位文件夹素材…", "Locate folder media…"), () => _ = LocateMedia(folderId:item.Id)),
                CutBinMenu(item.Id), CopyBinMenu(item.Id), PasteBinMenu(item.Id),
                MoveEntryMenu(() => BinTargets(item.Id)),
                ProxyMenu(() => BinTargets(item.Id)),
                Item(Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project"), () => RemoveSelection())
            } };
            folderButtons[item.Id] = button;
            folderSymbols[item.Id] = symbol;
            rows.Children.Add(button);
        }
    }

    /// <summary>Offer destinations for moving project entries.</summary>
    private MenuItem MoveEntryMenu(Func<ulong[]> targets, Func<string[]>? scenes = null)
    {
        var menu = new MenuItem { Header = Labels.Translate("ui.ProjectBin.move_to_folder", "Move to folder") };
        menu.SubmenuOpened += (_, _) =>
        {
            menu.Items.Clear();
            var ids = targets();
            var excluded = ids.ToHashSet();
            foreach (var entry in entries)
                if (entry.Parent is ulong parent && excluded.Contains(parent)) excluded.Add(entry.Id);
            foreach (var folder in bins.Items.OfType<Folder>())
            {
                if (folder.Id is ulong id && excluded.Contains(id)) continue;
                var move = Item(folder.Id == null ? Labels.Translate("ui.ProjectBin.project_root", "Project root") : folder.Name,
                    () => Change(() =>
                    {
                        if (scenes != null) document.MoveCompositions(scenes(), folder.Id);
                        else document.EditBin(ids, folder.Id);
                    }));
                move.IsEnabled = scenes != null ? binScenes.Any(s => scenes().Contains(s.Key) && s.Parent != folder.Id) : entries.Any(e => ids.Contains(e.Id) && e.Parent != folder.Id);
                menu.Items.Add(move);
            }
        };
        menu.Items.Add(new MenuItem { IsEnabled = false });
        return menu;
    }

    /// <summary>Preview reference consequences before removing project entries.</summary>
    private void RequestRemoveEntries(ulong[] ids, string[]? scenes = null)
    {
        if (ids.Length == 0) return;
        var plan = document.BinRemoval(ids);
        var snapshot = scenes is { Length: > 0 } ? document.EffectsSnapshot : null;
        var title = Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project");
        var dialog = new Oak.Views.RemoveMediaView { DataContext = new Oak.Views.DialogHeading(title) };
        var body = dialog.Groups;

        // Wrap explanatory text in the confirmation window.
        static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

        // Summarize entries affected by removal.
        static ScrollViewer NameList(string[] names) => new()
        {
            MaxHeight = 110,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock
            {
                Text = string.Join("\n", names.Select(name => "• " + name)),
                TextWrapping = TextWrapping.Wrap
            }
        };

        // Append names for one affected group.
        void AddNames(string label, string[] names)
        {
            if (names.Length == 0) return;
            body.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(NameList(names));
        }

        // Offer dismissal when removal cannot proceed.
        void ShowCloseOnly(string message)
        {
            body.Children.Clear();
            if (message.Length > 0) body.Children.Add(Paragraph(message));
            var close = new Button { Content = Labels.Translate("ui.ProjectBin.close", "Close"), IsDefault = true, IsCancel = true };
            close.Click += (_, _) => dialog.Close();
            body.Children.Add(Row(close));
            close.Focus();
        }

        if (plan.Locked)
        {
            body.Children.Add(Paragraph(Labels.Translate("ui.ProjectBin.unlock_the_tracks_using_these_items", "Unlock the tracks using these items before removing them.")));
            AddNames(Labels.Translate("ui.ProjectBin.affected_sequences", "Affected sequences:"), plan.SequenceNames);
            AddNames(Labels.Translate("ui.ProjectBin.selected_items", "Selected items:"), plan.ItemNames);
            var close = new Button { Content = Labels.Translate("ui.ProjectBin.close", "Close"), IsDefault = true, IsCancel = true };
            close.Click += (_, _) => dialog.Close();
            body.Children.Add(Row(close));
            _ = dialog.ShowDialog(this);
            close.Focus();
            return;
        }

        body.Children.Clear();
        int count = (plan.ItemNames.Length > 0 ? plan.ItemNames.Length : ids.Length) + (scenes?.Length ?? 0);
        if (plan.IncludesDescendants)
            body.Children.Add(Paragraph(Labels.Translate("ui.ProjectBin.remove_contents",
                "All items in the selected folders and subfolders will be removed from the project. Files on disk will be kept.")));
        string confirmLabel;
        if (plan.ClipCount > 0)
        {
            string clips = plan.ClipCount == 1
                ? Labels.Translate("ui.ProjectBin.1_timeline_clip", "1 timeline clip")
                : Labels.Format("ui.ProjectBin.0_timeline_clips", "{0} timeline clips", plan.ClipCount);
            body.Children.Add(Paragraph(Labels.Format("ui.ProjectBin.removing_the_selection_from_the_project", "Removing the selection from the project will also remove {0}, leaving gaps on the timeline. Files on disk will be kept.", clips)));
            AddNames(Labels.Translate("ui.ProjectBin.affected_sequences", "Affected sequences:"), plan.SequenceNames);
            confirmLabel = Labels.Translate("ui.ProjectBin.remove_with_clips", "Remove with clips");
        }
        else
        {
            body.Children.Add(Paragraph(Labels.Format("ui.ProjectBin.remove_0_item_s_from_the", "Remove {0} item(s) from the project? Files on disk will be kept.", count)));
            confirmLabel = title;
        }
        AddNames(Labels.Translate("ui.ProjectBin.selected_items", "Selected items:"), plan.ItemNames);

        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true, IsDefault = true };
        if (snapshot != null)
            AddNames(Local("合成", "Compositions"),binScenes.Where(s=>scenes!.Contains(s.Key)).Select(s=>s.Name).ToArray());
        var confirm = new Button { Content = confirmLabel };
        if (snapshot != null && document.CompositionsInUse(scenes!))
        {
            confirm.IsEnabled = false;
            body.Children.Add(Paragraph(Local("合成仍被引用，请先在合成菜单中查找引用。", "Composition still in use. Check Find uses in its menu.")));
        }
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) =>
        {
            try
            {
                if (snapshot != null && snapshot != document.EffectsSnapshot)
                    throw new InvalidOperationException(Local("合成已变更，请重新选择", "Composition changed. Select again."));
                Change(() => document.RemoveFromBin(ids, plan, scenes));
                dialog.Close();
            }
            catch (Exception ex)
            {
                var message = ex.Message;
                if (message.Contains("locked", StringComparison.OrdinalIgnoreCase))
                    message = Labels.Translate("ui.ProjectBin.unlock_the_tracks_using_these_items", "Unlock the tracks using these items before removing them.");
                else if (message.Contains("not empty", StringComparison.OrdinalIgnoreCase))
                    message = "Project selection changed";
                else if (message.Contains("in use", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("timeline", StringComparison.OrdinalIgnoreCase))
                    message = Labels.Translate("ui.ProjectBin.a_timeline_still_uses_the_selection", "A timeline still uses the selection, so it cannot be removed.");
                if (message == "Project selection changed") message = Labels.Translate("ui.ProjectBin.the_project_changed_select_the_items", "The project changed. Select the items again.");
                ShowCloseOnly(message);
            }
        };
        body.Children.Add(Row(cancel, confirm));
        _ = dialog.ShowDialog(this);
        cancel.Focus();
    }
}
