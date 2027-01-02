using Avalonia.Controls;
using Avalonia.Interactivity;
using OakEffects;

internal sealed partial class Workspace
{
    private Oak.Views.EditorMenu? workspaceMenu;
    private MenuItem[] editHeadings = [];
    private string menuPage = "edit";

    private static void ActivateMenuButton(Button? button)
    {
        if (button?.IsEffectivelyEnabled == true)
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private void PrepareWorkspaceMenus(Oak.Views.EditorMenu layout, MenuItem[] headings)
    {
        workspaceMenu = layout;
        editHeadings = headings;
        foreach (var head in new[] { layout.CompositionCommands,layout.LayerCommands,layout.KeyCommands })
            foreach (var item in head.Items.OfType<MenuItem>())
            {
                var command=(string)item.Tag!;
                if (command=="solid" || EffectsView.Gestures.ContainsKey(command))
                    head.SubmenuOpened+=(_,_)=>item.InputGesture=effectsView?.BindingFor(command);
                if (EffectsView.Gestures.TryGetValue(command,out var gesture)) item.InputGesture=gesture;
                item.Click += (_,_) => Try(() => effectsView?.RunCommand(command));
            }

        var media = layout.MediaCommands.Items;
        media.Add(Item(Labels.Import,() => Pick(Operation.Import),"Ctrl+I"));
        media.Add(Item(L.T("New composition…"), NewCompositionDialog));
        media.Add(Item(Labels.Translate("ui.MediaBrowser.new_folder","New folder"),NewBinFolder));
        media.Add(Item(Labels.Create,NewSequenceDialog));
        media.Add(new Separator());
        media.Add(Item(Labels.ListView,() => SetBrowser(false)));
        media.Add(Item(Labels.GridView,() => SetBrowser(true)));
        var delivery = layout.DeliverCommands.Items;
        delivery.Add(Item(Local("添加到队列","Add to queue"),() =>
            ActivateMenuButton((ExportSlot.Content as Oak.Views.SequenceExportView)?.Enqueue)));
        delivery.Add(Item(Local("开始渲染","Start rendering"),() => ActivateMenuButton(JobQueue.Start)));
        delivery.Add(Item(Local("取消任务","Cancel job"),() => ActivateMenuButton(JobQueue.CancelJob)));
        delivery.Add(Item(Local("导回素材库","Import to bin"),() => ActivateMenuButton(JobQueue.ImportResult)));
        layout.EffectsWindows.Header = Labels.WindowMenu;
        for (int i=0; i<PanelTitles.Length; i++)
        {
            int index=i;
            layout.EffectsWindows.Items.Add(Item(L.T(PanelTitles[i]),() => effectsPanels[index].FocusPanel(0)));
        }
        layout.EffectsWindows.Items.Add(Item(L.T("Node graph"),() => effectsView?.ShowGraph?.Invoke()));
        layout.EffectsWindows.Items.Add(Item(Labels.Project,() => effectsPanels[0].FocusPanel(1)));
        layout.EffectsWindows.Items.Add(Item(L.T("Effects"),() =>
        {
            effectsPanels[2].Select(1);
            effectsBrowser!.Search.Focus();
        }));
        layout.EffectsWindows.Items.Add(Item(Labels.Ai,() =>
        {
            right.FocusPanel(3);
            question.Focus();
        }));
        layout.EffectsWindows.Items.Add(new Separator());
        layout.EffectsWindows.Items.Add(Item(Local("重置面板布局","Reset panel layout"),() => effectsPanels[0].ResetGroups()));
        SwitchMenus(menuPage);
    }

    private void SwitchMenus(string page)
    {
        menuPage=page;
        if (workspaceMenu is not { } layout) return;
        var heads = page switch
        {
            "effects" => new[] { layout.CompositionCommands,layout.LayerCommands,layout.EffectCommands,layout.KeyCommands,layout.EffectsWindows },
            "media" => [layout.MediaCommands],
            "deliver" => [layout.DeliverCommands],
            _ => editHeadings[1..^1]
        };
        if (page == "effects" && layout.EffectCommands.Items.Count == 0)
        {
            effectsView!.PopulateEffects(layout.EffectCommands);
            layout.EffectCommands.IsEnabled = effectsView.Model.HasLayer;
        }
        while (menu.Items.Count > 1) menu.Items.RemoveAt(menu.Items.Count-1);
        if (page != "edit")
        {
            var edit = new MenuItem { Header=Labels.EditMenu };
            var undoEntry = Item(Labels.Undo,() => HistoryStep(false));
            var redoEntry = Item(Labels.Redo,() => HistoryStep(true));
            edit.SubmenuOpened += (_,_) =>
            {
                undoEntry.IsEnabled = CanUndo;
                redoEntry.IsEnabled = CanRedo;
            };
            edit.Items.Add(undoEntry);
            edit.Items.Add(redoEntry);
            menu.Items.Add(edit);
        }
        foreach (var head in heads) menu.Items.Add(head);
        menu.Items.Add(layout.HelpMenu);
    }
}
