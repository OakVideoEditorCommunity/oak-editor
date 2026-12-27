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
    private void NewBinFolder()
    {
        var parent = (bins.SelectedItem as Folder)?.Id;
        AskValue(Labels.Translate("ui.MediaBrowser.new_folder", "New folder"), "", name => Change(() => document.NewFolder(name.Trim(), parent)));
    }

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

    private static string BinDisplayName(EditorSession.BinEntry entry) =>
        string.IsNullOrEmpty(entry.Folder) ? $"#{entry.Id}" : entry.Folder;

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

    private void SelectBinFolder(ulong? id)
    {
        if ((bins.SelectedItem as Folder)?.Id == id) return;
        bins.SelectedItem = bins.Items.OfType<Folder>().First(folder => folder.Id == id);
        mediaScroll.Focus();
    }

    private void SelectParentBinFolder()
    {
        if ((bins.SelectedItem as Folder)?.Id is not ulong id) return;
        SelectBinFolder(entries.FirstOrDefault(entry => entry.Id == id && entry.Folder != null)?.Parent);
    }

    private readonly HashSet<ulong> folderSelection = [];

    private void SelectFolder(ulong id, KeyModifiers modifiers)
    {
        chosenSequence = null;
        bool additive = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (!additive) mediaSelection.Clear();
        var order = folderButtons.Keys.ToList();
        int from = chosenFolder is ulong anchor ? order.IndexOf(anchor) : -1;
        int to = order.IndexOf(id);
        if (modifiers.HasFlag(KeyModifiers.Shift) && from >= 0 && to >= 0)
        {
            if (!additive) folderSelection.Clear();
            folderSelection.UnionWith(order.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1));
        }
        else
        {
            BoxSelection.Update(folderSelection, [id], modifiers & ~KeyModifiers.Shift);
            chosenFolder = id;
        }
        RefreshSelection();
    }

    // Only act on the selection when the context item belongs to it.
    private ulong[] BinTargets(ulong id)
    {
        if (folderSelection.Count == 0 && mediaButtons.ContainsKey(id))
            return BrowserMediaTargets(id, mediaSelection, mediaButtons.Keys);
        return folderSelection.Contains(id) || mediaSelection.Contains(id) ? SelectedEntries() : [id];
    }

    // A folder is a project bin, never a directory on the media volume.
    private void DrawFolders(ulong? parent, string query)
    {
        foreach (var item in entries.Where(e => e.Folder != null && e.Parent == parent &&
            e.Folder.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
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
                CutBinMenu(item.Id), CopyBinMenu(item.Id), PasteBinMenu(item.Id),
                MoveEntryMenu(() => BinTargets(item.Id)),
                ProxyMenu(() => BinTargets(item.Id)),
                Item(Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project"), () => RequestRemoveEntries(BinTargets(item.Id)))
            } };
            folderButtons[item.Id] = button;
            folderSymbols[item.Id] = symbol;
            rows.Children.Add(button);
        }
    }

    private MenuItem MoveEntryMenu(Func<ulong[]> targets)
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
                    () => Change(() => document.EditBin(ids, folder.Id)));
                move.IsEnabled = entries.Any(e => ids.Contains(e.Id) && e.Parent != folder.Id);
                menu.Items.Add(move);
            }
        };
        menu.Items.Add(new MenuItem { IsEnabled = false });
        return menu;
    }

    private void RequestRemoveEntries(ulong[] ids)
    {
        if (ids.Length == 0) return;
        var plan = document.BinRemoval(ids);
        var title = Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project");
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            MaxHeight = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = body
        };

        static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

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

        void AddNames(string label, string[] names)
        {
            if (names.Length == 0) return;
            body.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(NameList(names));
        }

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
        int count = plan.ItemNames.Length > 0 ? plan.ItemNames.Length : ids.Length;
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
        var confirm = new Button { Content = confirmLabel };
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) =>
        {
            try
            {
                Change(() => document.RemoveFromBin(ids, plan));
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
