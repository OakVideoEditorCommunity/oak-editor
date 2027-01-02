using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private readonly Oak.Views.MediaPanel browserView = new();
    private TextBox mediaSearch => browserView.SearchBox;
    private readonly ComboBox bins = new() { IsVisible = false };
    private readonly Grid binNavigation = new() { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 2 };
    private readonly Button binParent = new();
    private readonly StackPanel binBreadcrumbs = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer binPathScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private ScrollViewer mediaScroll => browserView.MediaViewport;
    private WrapPanel mediaActions => browserView.SelectionActions;
    private TextBlock mediaCount => browserView.CountLabel;
    private TextBlock browserProjectName => browserView.ProjectTitle;
    private Panel rows = new StackPanel();
    private Button listMode = null!, gridMode = null!;
    private bool gridMedia = App.Defaults.Grid, loadingBins;
    private ulong? chosenMedia, chosenFolder;
    private readonly HashSet<ulong> selectedSequences = [];
    private Button? rangeAnchor;
    private ProjectDocument? drawnDocument;
    private ulong? drawnSequence;
    private IReadOnlyList<Sequence> binSequences = [];
    private IReadOnlyList<Footage> binSources = [];
    private sealed record Folder(ulong? Id, string Name)
    {
        /// <summary>Use the entry name as its display label.</summary>
        public override string ToString() => Name;
    }
    private IReadOnlyList<EditorSession.BinEntry> entries = [];
    private readonly Dictionary<ulong, Button> mediaButtons = [];
    private readonly Dictionary<ulong, Button> sequenceButtons = [];
    private readonly Dictionary<ulong, Button> folderButtons = [];
    private readonly Dictionary<ulong, PathIcon> folderSymbols = [];
    private readonly Dictionary<ulong, TextBlock> sequenceSymbols = [];
    private readonly Dictionary<ulong, TextBlock> mediaSymbols = [];
    private readonly List<(Footage Source, Image Image)> posters = [];
    private CancellationTokenSource? posterRequest;

    private sealed record SceneDrag(ProjectDocument Document, string[] Keys);
    private static readonly DataFormat<SceneDrag> SceneFormat = DataFormat.CreateInProcessFormat<SceneDrag>("oak-composition");
    private readonly HashSet<string> selectedScenes = [];
    private string[] SceneTargets(string key) => selectedScenes.Contains(key) ? selectedScenes.ToArray() : [key];
    private (string Key, string Name, ulong? Parent)[] binScenes = [];
    private readonly Dictionary<string, Button> sceneButtons = [];
    private string? sceneSnapshot;

    private void RenameScene(string key, string name) =>
        AskValue(Local("重命名合成", "Rename composition"), name, value =>
            Change(() => document.RenameComposition(key, value)));

    private void RemoveSelection()
    {
        var ids = SelectionIds();
        if (ids.Length != 0) RequestRemoveEntries(ids, selectedScenes.ToArray());
        else if (selectedScenes.Count > 0) RemoveScenes(selectedScenes.ToArray());
    }

    private void RemoveScenes(string[] keys)
    {
        var title = Local("删除合成", "Delete composition");
        var dialog = new Oak.Views.RemoveMediaView { DataContext = new Oak.Views.DialogHeading(title) };
        var body = dialog.Groups.Children;
        var snapshot = document.EffectsSnapshot;
        var used = keys.ToDictionary(k=>k,k=>document.CompositionUses(k).Select(u=>u.Name).ToArray());
        var names = binScenes.Where(s => keys.Contains(s.Key))
            .Select(s => used[s.Key].Length > 0 ? s.Name + " ← " + string.Join(", ",used[s.Key]) : s.Name);
        body.Add(new TextBlock { Text = string.Join("\n", names), TextWrapping = TextWrapping.Wrap });
        var cancel = new Button { Content = Local("取消", "Cancel"), IsCancel = true, IsDefault = true };
        cancel.Click += (_,_) => dialog.Close();
        var remove = new Button { Content = title, IsEnabled = !document.CompositionsInUse(keys) };
        remove.Click += (_,_) => Try(() =>
        {
            if (snapshot != document.EffectsSnapshot) throw new InvalidOperationException(Local("合成已变更，请重新选择", "Composition changed. Select again."));
            Change(() => document.DeleteCompositions(keys));
            dialog.Close();
        });
        body.Add(Row(remove, cancel));
        _ = dialog.ShowDialog(this);
    }

    private void NewCompositionDialog()
    {
        EnsureApplied();
        var dialog = new OakEffects.ProjectDialog(selected ?? DefaultFormat, (name, width, height, duration, fps) =>
        {
            Change(() => document.CreateComposition(name, width, height, duration, fps, (bins.SelectedItem as Folder)?.Id));
            SelectPage("effects");
        });
        _ = dialog.ShowDialog(this);
    }

    /// <summary>Assemble project browsing controls and the media list.</summary>
    private Control BuildBrowser()
    {
        // Build project actions for the browser context menu.
        ContextMenu ProjectMenu() => new() { Items = {
            Item(Labels.Translate("ui.MediaBrowser.rename_project", "Rename project"), RenameProject),
            Item(Labels.Translate("ui.MediaBrowser.project_properties", "Project properties"), EditProjectSettings),
        } };
        var panel = browserView;
        panel.DataContext = new Oak.Views.MediaPanelModel(Labels.SearchMedia);
        var projectHeader = panel.ProjectHeader;
        projectHeader.Background = Panels.Surface;
        projectHeader.ContextMenu = ProjectMenu();

        listMode = ActionButton(Labels.ListView, () => SetBrowser(false));
        gridMode = ActionButton(Labels.GridView, () => SetBrowser(true));
        Control[] actions = [
            ActionButton(Labels.Import, () => Pick(Operation.Import), "Ctrl+I"),
            ActionButton(Labels.Create, NewSequenceDialog),
            ActionButton(OakEffects.L.T("New composition…"), NewCompositionDialog),
            ActionButton(Labels.Translate("ui.MediaBrowser.new_folder", "New folder"), NewBinFolder),
            ActionButton(Labels.ExportProject, () => Pick(Operation.Save), "Ctrl+Shift+S"), listMode, gridMode ];
        for (int i=0;i<actions.Length;i++) panel.Actions.Children.Insert(i,actions[i]);
        AutomationProperties.SetName(mediaSearch, Labels.SearchMedia);
        PanelSearch.Attach(panel, mediaSearch, () => rows.Children.OfType<Button>().FirstOrDefault());
        mediaSearch.TextChanged += (_, _) =>
        {
            mediaScroll.Offset = default;
            Try(DrawBrowser);
        };
        bins.SelectionChanged += (_, _) => { if (!loadingBins) Try(DrawBrowser); };
        mediaScroll.ScrollChanged += (_, _) => RefreshPosters();
        panel.Tools.Children.Insert(2, BuildBinNavigation());
        var jobs = new Button { Content = Local("代理队列", "Proxy queue") };
        jobs.Click += (_, _) => ShowProxyJobs(jobs);
        panel.BottomActions.Children.Add(jobs);
        panel.BottomActions.Children.Add(cancelQueue);
        cancelQueue.Click += (_, _) => proxyCancel?.Cancel();
        mediaScroll.ContextMenu = new ContextMenu { Items = {
            Item(Labels.Create, NewSequenceDialog),
            Item(OakEffects.L.T("New composition…"), NewCompositionDialog),
            Item(Labels.Translate("ui.MediaBrowser.new_folder", "New folder"), NewBinFolder),
            Item(Labels.Import, () => Pick(Operation.Import)),
            Item(Labels.ImportSequences, () => Pick(Operation.ImportSequences)),
            Item(Labels.Translate("menu.edit.paste", "Paste"), () => PasteBin((bins.SelectedItem as Folder)?.Id)),
            ProxyMenu(SelectedEntries),
            Item(Labels.SelectAll, () => SelectAllMedia(true)),
            Item(Labels.SelectNone, () => SelectAllMedia(false)),
            Item(Labels.CreateCameras, CreateCameras),
            Item(Labels.Translate("ui.MediaBrowser.rename_project", "Rename project"), RenameProject),
            Item(Labels.Translate("ui.MediaBrowser.project_properties", "Project properties"), EditProjectSettings),
        } };
        panel.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!picking && BrowserDelete(e)) { e.Handled = true; return; }
            if (picking || TextOrPickerHasFocus(e) || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta)) return;
            switch (e.Key)
            {
                case Key.A: SelectAllMedia(true); break;
                case Key.X:
                case Key.C:
                    Try(() => CopyBinSelection(e.Key == Key.X));
                    break;
                case Key.V: Try(() => PasteBin((bins.SelectedItem as Folder)?.Id)); break;
                default: return;
            }
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(panel, true);
        DragDrop.AddDragOverHandler(panel, (_, e) => ExternalFiles(e, false));
        DragDrop.AddDropHandler(panel, (_, e) => ExternalFiles(e, true));
        return panel;
    }

    /// <summary>Reconcile browser data after the document changes.</summary>
    private void ReloadBrowser(IReadOnlyList<Sequence> sequences, IReadOnlyList<Footage> sources)
    {
        if (!ReferenceEquals(drawnDocument, document))
        {
            binClipboard = null;
            selectedScenes.Clear();
            selectedSequences.Clear();
            rangeAnchor = null;
            folderSelection.Clear();
            chosenFolder = null;
        }
        var nextEntries = document.BinEntries;
        var snapshot = document.EffectsSnapshot;
        var scenes = binScenes;
        if (snapshot != sceneSnapshot)
        {
            var data = snapshot.Length == 0 ? null : ProjectDocument.ReadEffects(snapshot);
            scenes = data == null ? [] : data["Scenes"]!.AsArray().Where(s => s?["Id"] != null).Select(s =>
            {
                string key = s!["Id"]!.ToString();
                return (key, s["Name"]!.ToString(), data["SceneFolders"]?[key]?.GetValue<ulong>());
            }).ToArray();
            sceneSnapshot = snapshot;
        }
        // Timeline edits change the document revision without changing the bin.
        // Keep the live buttons, menus, scroll position and pending poster jobs.
        // Compare full values in display order because handlers capture records.
        if (ReferenceEquals(drawnDocument, document) && drawnSequence == selection &&
            binSequences.SequenceEqual(sequences) && binSources.SequenceEqual(sources) &&
            entries.SequenceEqual(nextEntries) && scenes.SequenceEqual(binScenes))
        {
            browserProjectName.Text = document.ProjectName;
            // Restoring journal history clears selection outside the browser.
            if (chosenMedia.HasValue && !mediaSelection.Contains(chosenMedia.Value))
                RefreshSelection();
            else
                UpdateProxyButtons();
            return;
        }
        binScenes = scenes;
        binSequences = sequences;
        binSources = sources;
        entries = nextEntries;
        var previous = (bins.SelectedItem as Folder)?.Id;
        var folders = new List<Folder> { new(null, Labels.AllMedia) };
        foreach (var entry in entries)
            if (entry.Folder != null) folders.Add(new(entry.Id, BinDisplayName(entry)));
        loadingBins = true;
        bins.ItemsSource = folders;
        bins.SelectedIndex = Math.Max(0, folders.FindIndex(f => f.Id == previous));
        loadingBins = false;
        DrawBrowser();
    }

    /// <summary>Install the sequences and sources used for browsing.</summary>
    private void SetBrowser(bool grid)
    {
        if (preferences.Grid != grid)
        {
            var next = preferences with { Grid = grid };
            if (!App.Smoke) next.Save(SettingsFile);
            preferences = App.Defaults = next;
        }
        gridMedia = grid;
        DrawBrowser();
    }

    /// <summary>Render entries for the current folder, view and query.</summary>
    private void DrawBrowser()
    {
        StopBrowser();
        browserProjectName.Text = document?.ProjectName ?? "";
        mediaButtons.Clear();
        sceneButtons.Clear();
        sequenceButtons.Clear();
        folderButtons.Clear();
        folderSymbols.Clear();
        sequenceSymbols.Clear();
        mediaSymbols.Clear();
        proxyButtons.Clear();
        mediaActions.Children.Clear();
        rows = gridMedia ? new WrapPanel() : new StackPanel { Spacing = 1 };
        var overlay = new Canvas { IsHitTestVisible = false };
        var surface = new Grid { Background = Brushes.Transparent, Children = { rows, overlay } };
        mediaScroll.Content = surface;
        BoxSelection.Attach(surface, overlay, () => true, (area, modifiers, _) =>
        {
            mediaScroll.Focus();
            rangeAnchor = null;
            chosenFolder = null;
            BoxSelection.Update(selectedScenes, area is { } scenesArea ? BoxSelection.Hits(surface,sceneButtons,scenesArea) : [], modifiers);
            BoxSelection.Update(selectedSequences, area is { } seqArea ? BoxSelection.Hits(surface,sequenceButtons,seqArea) : [], modifiers);
            BoxSelection.Update(folderSelection, area is { } box ? BoxSelection.Hits(surface, folderButtons, box) : [], modifiers);
            BoxSelection.Update(mediaSelection, area is { } rect ? BoxSelection.Hits(surface, mediaButtons, rect) : [], modifiers);
            RefreshSelection();
        });
        mediaCount.Foreground = Panels.Muted;
        listMode.Background = gridMedia ? Panels.Surface : Panels.Accent;
        gridMode.Background = gridMedia ? Panels.Accent : Panels.Surface;
        string query = mediaSearch.Text?.Trim() ?? "";
        var folder = (bins.SelectedItem as Folder)?.Id;
        DrawBinNavigation(folder);
        // Root is a real location (null parent). Search and selection must see the
        // same direct children as the breadcrumb, even in deeply nested bins.
        var visible = entries.Where(entry => entry.Parent == folder).Select(entry => entry.Id).ToHashSet();
        // Older projects may list sequences outside the mounted bin tree.
        if (folder == null)
            visible.UnionWith(binSequences.Select(s => s.Id).Except(entries.Select(e => e.Id)));
        // Apply the name filter only within this folder.
        bool Match(ulong id, string name) => visible.Contains(id) &&
            name.Contains(query, StringComparison.OrdinalIgnoreCase);
        DrawFolders(folder, query);
        folderSelection.IntersectWith(folderButtons.Keys);
        if (chosenFolder is ulong selectedFolder && !folderButtons.ContainsKey(selectedFolder)) chosenFolder = null;
        var folders = entries.Where(e => e.Folder != null).Select(e => e.Id).ToHashSet();
        foreach (var scene in binScenes)
        {
            var parent = scene.Parent is ulong id && folders.Contains(id) ? scene.Parent : null;
            if (parent != folder || !scene.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            var label = OakEffects.L.T("Composition");
            var modifiers = KeyModifiers.None;
            void SelectScene() => SelectBinEntry(sceneButtons[scene.Key], modifiers);
            var entry = MediaEntry(scene.Name, "FX", label, SelectScene, out _);
            entry.AddHandler(PointerPressedEvent, (_, e) =>
            {
                modifiers = e.KeyModifiers;
                if (e.GetCurrentPoint(entry).Properties.IsRightButtonPressed && !selectedScenes.Contains(scene.Key))
                    SelectScene();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            WireMediaActivation(entry, () => OpenComposition(scene.Key));
            WireDrag(entry, () => DataTransferItem.Create(SceneFormat, new SceneDrag(document!,SceneTargets(scene.Key))),
                DragDropEffects.Copy | DragDropEffects.Move);
            ToolTip.SetTip(entry, $"{label} · {scene.Name}");
            entry.ContextMenu = new ContextMenu { Items = {
                Item(Labels.OpenMedia, () => OpenComposition(scene.Key)),
                ProxyMenu(() => selectedScenes.Contains(scene.Key) ? SelectedEntries() : []),
                Item(Local("重命名合成", "Rename composition"), () => RenameScene(scene.Key, scene.Name)),
                ReferencesMenu(scene.Key),
                Item(Local("独立复制（含嵌套合成）", "Duplicate with nested compositions"), () => Change(() => document!.CopyCompositionTree(scene.Key))),
                Item(Local("删除合成", "Delete composition"), () => RemoveSelection()),
                Item(Labels.Translate("menu.edit.cut", "Cut"), () => CopyBinSelection(true)),
                Item(Labels.Translate("menu.edit.copy", "Copy"), () => CopyBinSelection(false)),
                MoveEntryMenu(() => [], () => SceneTargets(scene.Key))
            } };
            sceneButtons.Add(scene.Key, entry);
            rows.Children.Add(entry);
        }
        selectedScenes.IntersectWith(sceneButtons.Keys);
        foreach (var seq in binSequences.Where(s => Match(s.Id, s.Name)))
        {
            var modifiers = KeyModifiers.None;
            var entry = MediaEntry(seq.Name, "▤", $"{seq.Width} × {seq.Height}",
                () => SelectBinEntry(sequenceButtons[seq.Id],modifiers), out var symbol);
            entry.AddHandler(PointerPressedEvent, (_, e) =>
            {
                modifiers = e.KeyModifiers;
                if (e.GetCurrentPoint(entry).Properties.IsRightButtonPressed && !selectedSequences.Contains(seq.Id))
                    SelectBinEntry(entry, KeyModifiers.None);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            entry.KeyDown += (_,e) => modifiers = e.KeyModifiers;
            WireMediaActivation(entry, () =>
            {
                if (compositor.IsVisible) SelectPage("edit");
                OpenSequence(seq);
            });
            WireDrag(entry, () => DataTransferItem.Create(SequenceFormat,
                new SequenceDrag(this, document!, seq.Id)), DragDropEffects.Copy | DragDropEffects.Move);
            ToolTip.SetTip(entry, $"{seq.Name} · {seq.FrameRate.Numerator}/{seq.FrameRate.Denominator} fps");
            entry.ContextMenu = new ContextMenu { Items = {
                Item(Labels.Translate("ui.AssistantSessions.rename", "Rename"), () => RenameSequence(seq)),
                Item(Labels.Properties, () => EditSequenceProperties(seq)),
                ProxyMenu(() => selectedSequences.Contains(seq.Id) ? SelectedEntries() : []),
                Item(Labels.Translate("menu.edit.cut", "Cut"), () => CopyBinSelection(true)),
                MoveEntryMenu(() => [seq.Id]),
                Item(Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project"), () => RemoveSelection())
            } };
            sequenceButtons.Add(seq.Id, entry);
            sequenceSymbols.Add(seq.Id, symbol);
            rows.Children.Add(entry);
        }
        var names = entries.ToDictionary(entry => entry.Id, entry => entry.Label);
        foreach (var item in binSources)
        {
            string file = Path.GetFileName(item.Path);
            string name = names.GetValueOrDefault(item.Id) is { Length: > 0 } label ? label : file;
            if (!Match(item.Id, name) && !Match(item.Id, file)) continue;
            var modifiers = KeyModifiers.None;
            var entry = MediaEntry(name, item.Width > 0 ? "▶" : "♫", item.Width > 0 ?
                $"{item.Width} × {item.Height}" : Path.GetExtension(file), () => SelectMedia(item, modifiers), out _, item);
            entry.AddHandler(PointerPressedEvent, (_, e) =>
            {
                modifiers = e.KeyModifiers;
                if (e.GetCurrentPoint(entry).Properties.IsRightButtonPressed && !mediaSelection.Contains(item.Id))
                    ChooseMedia(item);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            entry.KeyDown += (_, e) =>
            {
                // Modifier changes while the pointer is down must not turn a
                // Ctrl-click into an exclusive selection before the drag.
                if (e.Key is Key.Space or Key.Enter) modifiers = e.KeyModifiers;
            };
            entry.ContextMenu = new ContextMenu { Items = {
                Item(Labels.OpenMedia, () => ShowSource(item)),
                Item(Local("重命名", "Rename"), () => RenameBinItem(item.Id)),
                Item(Local("重定位素材…","Locate media…"), () => _ = LocateMedia(fileId:item.Id)),
                Item(Local("添加到合成","Add to composition"), () =>
                {
                    var sources = mediaSelection.Contains(item.Id) ? SelectedSources() : [item];
                    SelectPage("effects");
                    effectsView!.AttachSources(sources,false,false);
                }),
                Item(Labels.Translate("ui.MediaBrowser.append_selection", "Append selection"), AppendSelectedMedia),
                Item(Labels.SelectAll, () => SelectAllMedia(true)),
                Item(Labels.SelectNone, () => SelectAllMedia(false)),
                Item(Labels.CreateCameras, CreateCameras),
                CutBinMenu(item.Id), CopyBinMenu(item.Id),
                ProxyMenu(() => BinTargets(item.Id)),
                MoveEntryMenu(() => BinTargets(item.Id)),
                Item(Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project"), () => RequestMediaRemoval(item.Id))
            } };
            if (item.HasAudio) entry.ContextMenu.Items.Add(Item(Labels.Translate("ui.MediaBrowser.audio_channels", "Audio channels…"), () => EditChannels(item)));
            WireDrag(entry, () => DataTransferItem.Create(MediaFormat, MediaPayload(item, modifiers)), DragDropEffects.Copy | DragDropEffects.Move);
            WireMediaActivation(entry, () =>
            {
                if (compositor.IsVisible) effectsView!.AttachSources([item], false, false);
                else ShowSource(item);
            });
            ToolTip.SetTip(entry, item.Path);
            mediaButtons.Add(item.Id, entry);
            rows.Children.Add(entry);
        }
        if (rows.Children.Count == 0)
            surface.Children.Add(new TextBlock
            {
                IsHitTestVisible = false, Margin = new Thickness(12), Foreground = Panels.Muted,
                TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center,
                Text = query.Length == 0
                    ? Local("文件夹为空，可将素材拖到这里", "Empty folder. Drop media here to import.")
                    : Local("没有匹配的素材，按 Esc 清空搜索", "No matches. Press Esc in search to clear.")
            });
        mediaCount.Text = $"  {rows.Children.Count}";
        selectedSequences.IntersectWith(sequenceButtons.Keys);
        mediaSelection.IntersectWith(mediaButtons.Keys);
        RefreshSelection();
        RefreshPosters();
        drawnDocument = document;
        drawnSequence = selection;
    }

    /// <summary>Distinguish a selection click from opening a source.</summary>
    private void WireMediaActivation(Button entry, Action open)
    {
        // Buttons handle pointer events themselves. Observe the second click
        // in the tunnel and let a drag cancel activation before release.
        IPointer? pending = null;
        Point origin = default;
        entry.AddHandler(PointerPressedEvent, (_, e) =>
        {
            pending = e.ClickCount == 2 && e.KeyModifiers == KeyModifiers.None &&
                e.GetCurrentPoint(entry).Properties.IsLeftButtonPressed
                ? e.Pointer : null;
            origin = e.GetPosition(entry);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        entry.PointerCaptureLost += (_, _) => pending = null;
        entry.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (pending == e.Pointer && ((Vector)(e.GetPosition(entry) - origin)).Length >= 5) pending = null;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        entry.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (pending != e.Pointer) return;
            pending = null;
            if (e.InitialPressMouseButton == MouseButton.Left &&
                ((Vector)(e.GetPosition(entry) - origin)).Length < 5) Try(open);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        entry.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Try(open);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>Resolve hover and selection colors together.</summary>
    private static void ApplyMediaButtonStyle(Button button, bool selected)
    {
        IBrush background = selected ? Panels.Accent : Panels.Surface;
        IBrush foreground = selected ? Panels.OnAccent : Panels.Text;
        button.Background = background;
        button.Foreground = foreground;
        button.Resources["ButtonBackground"] = background;
        button.Resources["ButtonBackgroundPointerOver"] = selected ? Panels.PrimaryHover : Panels.ControlHover;
        button.Resources["ButtonBackgroundPressed"] = selected ? Panels.PrimaryPressed : Panels.ControlPressed;
        button.Resources["ButtonBackgroundDisabled"] = selected ? Panels.Accent : Panels.ControlDisabled;
        button.Resources["ButtonForeground"] = foreground;
        button.Resources["ButtonForegroundPointerOver"] = foreground;
        button.Resources["ButtonForegroundPressed"] = foreground;
        button.Resources["ButtonForegroundDisabled"] = selected ? Panels.OnAccent : Panels.ControlDisabledText;
        button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushDisabled"] = Brushes.Transparent;
    }

    /// <summary>Choose an icon color that contrasts with the row.</summary>
    private IBrush MediaSymbolBrush(bool selected) => selected && !gridMedia ? Panels.OnAccent : Panels.Icon;

    private const string BinFolderIcon = "M0,3 H7 L9,5 H20 V18 H0 Z";

    /// <summary>Draw a folder independently of installed symbol fonts.</summary>
    private PathIcon FolderSymbol(bool selected = false) => new()
    {
        Data = StreamGeometry.Parse(BinFolderIcon),
        Foreground = MediaSymbolBrush(selected),
        Width = gridMedia ? 34 : 15,
        Height = gridMedia ? 25 : 11,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>Create a media button with a text glyph.</summary>
    private Button MediaEntry(string name, string icon, string info, Action select, out TextBlock symbol,
        Footage? source = null, bool selected = false)
    {
        var entrySymbol = new TextBlock { Text = icon, Foreground = MediaSymbolBrush(selected),
            VerticalAlignment = VerticalAlignment.Center };
        symbol = entrySymbol;
        if (source is { } itemSource) mediaSymbols[itemSource.Id] = entrySymbol;
        return MediaEntry(name, entrySymbol, info, select, source, selected);
    }

    /// <summary>Arrange the supplied icon and metadata for the active view.</summary>
    private Button MediaEntry(string name, Control entrySymbol, string info, Action select,
        Footage? source = null, bool selected = false)
    {
        var button = ActionButton(name, select);
        button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(5, 3);
        ApplyMediaButtonStyle(button, selected);
        AutomationProperties.SetName(button, name);
        var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (gridMedia)
        {
            var tile = new Grid { Height = 65, Background = Panels.Tile, Children = { entrySymbol } };
            entrySymbol.HorizontalAlignment = HorizontalAlignment.Center;
            if (source is { Width: > 0, Height: > 0 } video)
            {
                var image = new Image { Stretch = Stretch.Uniform };
                tile.Children.Add(image);
                posters.Add((video, image));
            }
            button.Width = 146;
            button.Content = new StackPanel { Spacing = 4, Children = { tile, label } };
        }
        else
        {
            var detail = new TextBlock { Text = info, FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
            var line = new Grid { ColumnDefinitions = new("18,*,Auto"), ColumnSpacing = 4, Children = { entrySymbol, label, detail } };
            Grid.SetColumn(label, 1);
            Grid.SetColumn(detail, 2);
            line.SizeChanged += (_, _) => detail.IsVisible = line.Bounds.Width > 192;
            button.Content = line;
        }
        return button;
    }

    private readonly HashSet<ulong> mediaSelection = [];
    private sealed record MediaDrag(Workspace Owner, ProjectDocument Document, Footage[] Sources, BinTransfer? Transfer = null);
    private static readonly DataFormat<MediaDrag> MediaFormat = DataFormat.CreateInProcessFormat<MediaDrag>("oak-media");

    /// <summary>Resolve selected media IDs against current sources.</summary>
    private MediaDrag MediaPayload(Footage item, KeyModifiers modifiers)
    {
        if (!mediaSelection.Contains(item.Id)) SelectMedia(item, modifiers);
        return new MediaDrag(this, document!, SelectedSources(), new(document!, BinTargets(item.Id)));
    }

    private Footage[] SelectedSources() => binSources.Where(f => mediaSelection.Contains(f.Id)).ToArray();

    /// <summary>Check whether the target accepts this media payload.</summary>
    private static bool CanDropMedia(TimelineTrack? track, IReadOnlyList<Footage> sources) =>
        track is { Locked: false, Media: not TrackMedia.Subtitle } && sources.Count > 0 &&
        sources.All(item => item.Width > 0 || item.HasAudio) &&
        sources.Any(item => track.Media == TrackMedia.Video ? item.Width > 0 : item.HasAudio);

    /// <summary>Use the selection only when it contains the clicked row.</summary>
    private static ulong[] BrowserMediaTargets(ulong target, HashSet<ulong> selection, IEnumerable<ulong> order)
    {
        bool selected = selection.Contains(target);
        return order.Where(id => selected ? selection.Contains(id) : id == target).ToArray();
    }

    /// <summary>Request removal from the project without touching source files.</summary>
    private void RequestMediaRemoval(ulong id) =>
        RemoveSelection();

    /// <summary>Route Delete according to the current browser selection.</summary>
    private MenuItem ReferencesMenu(string key)
    {
        var menu = new MenuItem { Header = Local("查找引用并替换", "Find uses and replace") };
        menu.SubmenuOpened += (_, args) => { if (args.Source != menu) return; Try(() =>
        {
            menu.Items.Clear();
            var current = document;
            foreach (var usage in current.CompositionUses(key))
            {
                var group = new MenuItem { Header = usage.Name };
                foreach (var other in binScenes.Where(s => s.Key != key))
                    group.Items.Add(Item(Local("替换为 ", "Replace with ") + other.Name, () =>
                    {
                        if (document == current) Change(() => usage.Replace(other.Key));
                    }));
                menu.Items.Add(group);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = Local("未被引用", "No references"), IsEnabled = false });
        }); };
        return menu;
    }

    private void RenameBinItem(ulong id)
    {
        var entry = entries.Single(e => e.Id == id);
        var name = entry.Label.Length > 0 ? entry.Label : Path.GetFileName(binSources.Single(s => s.Id == id).Path);
        AskValue(Local("重命名项目条目", "Rename project item"), name,
            value => Change(() => document.RenameBinEntry(id, value)));
    }

    private bool BrowserDelete(KeyEventArgs e)
    {
        if (!TextOrPickerHasFocus(e) && mediaScroll.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None &&
                mediaSelection.Count + folderSelection.Count + selectedSequences.Count + selectedScenes.Count == 1)
            {
                if (mediaSelection.Count + folderSelection.Count == 1)
                {
                    RenameBinItem(mediaSelection.Concat(folderSelection).Single());
                    return true;
                }
                if (selectedScenes.Count == 1)
                {
                    var scene = binScenes.Single(s => selectedScenes.Contains(s.Key));
                    RenameScene(scene.Key, scene.Name);
                    return true;
                }
                if (selectedSequences.Count == 1)
                {
                    RenameSequence(binSequences.Single(s => selectedSequences.Contains(s.Id)));
                    return true;
                }
            }
            if (e.Key == Key.R && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && mediaSelection.Count == 1)
            {
                _ = LocateMedia(fileId:mediaSelection.Single());
                return true;
            }
        }
        if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None ||
            TextOrPickerHasFocus(e) || !mediaScroll.IsKeyboardFocusWithin) return false;
        if (selectedScenes.Count > 0 || SelectionIds().Length != 0)
        {
            Try(RemoveSelection);
            return true;
        }
        foreach (var (id, button) in sequenceButtons.Concat(mediaButtons).Concat(folderButtons))
            if (button.IsKeyboardFocusWithin)
            {
                Try(() => RequestRemoveEntries([id]));
                return true;
            }
        return false;
    }

    /// <summary>Make a source the current browser item.</summary>
    private void ChooseMedia(Footage item) => SelectMedia(item, KeyModifiers.None);

    /// <summary>Apply modifier-based selection to the clicked source.</summary>
    private void SelectMedia(Footage item, KeyModifiers modifiers)
    {
        if (mediaButtons.TryGetValue(item.Id,out var button)) SelectBinEntry(button,modifiers);
    }

    private void SelectBinEntry(Button button, KeyModifiers modifiers)
    {
        int index = rows.Children.IndexOf(button);
        int start = rangeAnchor == null ? -1 : rows.Children.IndexOf(rangeAnchor);
        bool range = modifiers.HasFlag(KeyModifiers.Shift) && start >= 0 && index >= 0;
        bool additive = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (!range) rangeAnchor = button;
        var hits = range ? rows.Children.Skip(Math.Min(index,start)).Take(Math.Abs(index-start)+1)
            .OfType<Button>().Where(b => b.IsEnabled).ToHashSet() : new HashSet<Button> { button };
        void Apply<T>(Dictionary<T,Button> buttons, HashSet<T> selection) where T : notnull
        {
            if (!additive) selection.Clear();
            foreach (var (id,row) in buttons)
                if (hits.Contains(row) && !selection.Add(id) && !range && additive) selection.Remove(id);
        }
        Apply(folderButtons,folderSelection);
        Apply(sceneButtons,selectedScenes);
        Apply(sequenceButtons,selectedSequences);
        Apply(mediaButtons,mediaSelection);
        chosenFolder = folderSelection.FirstOrDefault(id => folderButtons[id] == button);
        if (chosenFolder == 0) chosenFolder = null;
        chosenMedia = mediaSelection.FirstOrDefault(id => mediaButtons[id] == button);
        RefreshSelection();
    }

    /// <summary>Select all eligible entries in the browser.</summary>
    private void SelectAllMedia(bool all)
    {
        selectedScenes.Clear();
        mediaSelection.Clear();
        rangeAnchor = null;
        selectedSequences.Clear();
        chosenFolder = null;
        folderSelection.Clear();
        if (all) selectedScenes.UnionWith(sceneButtons.Keys);
        if (all) selectedSequences.UnionWith(sequenceButtons.Keys);
        if (all) folderSelection.UnionWith(folderButtons.Keys);
        if (all) mediaSelection.UnionWith(mediaButtons.Where(pair => pair.Value.IsEnabled).Select(pair => pair.Key));
        RefreshSelection();
    }

    /// <summary>Repaint selection without rebuilding the media list.</summary>
    private void RefreshSelection()
    {
        foreach (var (key,button) in sceneButtons) ApplyMediaButtonStyle(button, selectedScenes.Contains(key));
        if (mediaSelection.Count == 0) chosenMedia = null;
        else if (!chosenMedia.HasValue || !mediaSelection.Contains(chosenMedia.Value)) chosenMedia = mediaSelection.First();
        if (MediaWorkspace.IsVisible) UpdateMediaPreview();
        int totalSelected = folderSelection.Count + mediaSelection.Count + selectedScenes.Count + selectedSequences.Count;
        mediaCount.Text = totalSelected > 0 ? $"  {totalSelected}/{folderButtons.Count + mediaButtons.Count + sceneButtons.Count + sequenceButtons.Count}" : $"  {rows.Children.Count}";
        foreach (var (id, button) in folderButtons)
        {
            bool active = folderSelection.Contains(id);
            ApplyMediaButtonStyle(button, active);
            if (folderSymbols.TryGetValue(id, out var symbol))
                symbol.Foreground = MediaSymbolBrush(active);
        }
        foreach (var (id, button) in sequenceButtons)
        {
            bool active = selectedSequences.Contains(id);
            ApplyMediaButtonStyle(button, active);
            if (sequenceSymbols.TryGetValue(id, out var symbol))
                symbol.Foreground = MediaSymbolBrush(active);
        }
        foreach (var (id, button) in mediaButtons)
        {
            bool chosen = mediaSelection.Contains(id);
            ApplyMediaButtonStyle(button, chosen);
            if (mediaSymbols.TryGetValue(id, out var symbol))
                symbol.Foreground = MediaSymbolBrush(chosen);
        }
        mediaActions.Children.Clear();
        proxyButtons.Clear();
        cancelQueue.IsVisible = proxyCancel != null;
        if (!chosenMedia.HasValue) return;
        var item = binSources.First(f => f.Id == chosenMedia.Value);
        if (!mediaButtons.TryGetValue(item.Id, out var current) || !current.IsEnabled) return;
        mediaActions.Children.Add(ActionButton(Labels.OpenMedia, () => ShowSource(item)));
        var append = ActionButton(mediaSelection.Count > 1 ? $"{Labels.Append} ({mediaSelection.Count})" :
            item.HasAudio ? item.Width > 0 ? Labels.AppendLinked : Labels.AppendAudio : Labels.Append, AppendSelectedMedia);
        append.IsEnabled = !picking;
        mediaActions.Children.Add(append);
        if (item.Width > 0 && !item.IsStill) mediaActions.Children.Add(ProxyButton(item.Id));
        if (proxySource == item.Id) cancelQueue.IsVisible = false;
    }

    // The last displayable frame precedes the exclusive end of a source
    // edit. Preserve the insertion boundary only until the next seek.
    private long? editBoundary;
    /// <summary>Place source media using insert or overwrite semantics.</summary>
    private void EditSource(bool insert)
    {
        var seq = ActiveSequence;
        var item = document.Sources.FirstOrDefault(s => s.Id == sourceViewer.Id);
        if (item.Id == 0) throw new InvalidOperationException(Labels.Select);
        var tracks = document.Tracks(seq.Id);
        // Find a destination by media kind and track order.
        ulong? Lane(TrackMedia media)
        {
            var rows = tracks.Where(t => t.Media == media).OrderBy(t => t.Index);
            return rows.FirstOrDefault(t => !t.Locked && timeline.Targets.Contains(t.Id))?.Id;
        }
        var duration = item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length;
        long count = FrameTime.Count(duration, seq.FrameRate);
        var (offset, length) = sourceViewer.SourceSelection(item.Id, seq.FrameRate, count) ?? (0, count);
        long start = editBoundary ?? sequenceViewer.Position;
        var video = item.Width > 0 ? Lane(TrackMedia.Video) : null;
        var audio = item.HasAudio ? Lane(TrackMedia.Audio) : null;
        if (video == null && audio == null) throw new InvalidOperationException(Labels.Target);
        Change(() => document.EditSource(seq, item, video, audio, start, length, offset, insert));
        sequenceViewer.Seek(start + length);
        if (sequenceViewer.Position < start + length) editBoundary = start + length;
    }

    /// <summary>Append the selected browser sources to the sequence.</summary>
    private void AppendSelectedMedia()
    {
        var items = SelectedSources();
        if (items.Length == 0) return;
        if (selected == null) { CreateOnDrop(items, []); return; }
        if (items.Length == 1) { AppendMedia(items[0]); return; }
        var seq = ActiveSequence;
        var first = document.Tracks(seq.Id).First(t => t.Index == 0 &&
            t.Media == (items.Any(i => i.Width > 0) ? TrackMedia.Video : TrackMedia.Audio));
        PlaceSelection(items, first.Id, FrameTime.Count(document.Length(seq.Id), seq.FrameRate));
    }

    /// <summary>Place selected sources at the requested timeline position.</summary>
    private void PlaceSelection(Footage[] items, ulong target, long start)
    {
        var seq = ActiveSequence;
        var plan = items.Select(item =>
        {
            var duration = item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length;
            var count = FrameTime.Count(duration, seq.FrameRate);
            var (offset, length) = sourceViewer.SourceSelection(item.Id, seq.FrameRate, count) ?? (0, count);
            return (item, offset, length);
        }).ToArray();
        Change(() => document.PlaceMedia(seq, target, start, plan));
    }

    private sealed record SequenceDrag(Workspace Owner, ProjectDocument Document, ulong SourceId);
    private static readonly DataFormat<SequenceDrag> SequenceFormat =
        DataFormat.CreateInProcessFormat<SequenceDrag>("oak-sequence");

    // Commit pending edits before switching the active sequence.
    private void OpenSequence(Sequence sequence)
    {
        EnsureApplied();
        Fill(sequence);
        DrawBrowser();
        status.Text = $"{Labels.Editing}   {sequence.Name}";
    }

    private bool OpenClip(ulong clip)
    {
        if (document.NestedSequence(clip) is not ulong nested) return OpenTitle(clip);
        Try(() => OpenSequence(document.Sequences.Single(s => s.Id == nested)));
        return true;
    }

    /// <summary>Insert a nested sequence at the drop point.</summary>
    private void DropSequence(ulong sourceId, TimelineTrack track, long start)
    {
        if (selected is not { } seq) throw new InvalidOperationException(Labels.Select);
        EnsureApplied();
        transport.Stop();
        Change(() => document.PlaceSequence(seq.Id, sourceId, track.Id, start));
    }

    private sealed record GeneratorDrag(Workspace Owner, VideoGenerator Kind);
    private static readonly DataFormat<GeneratorDrag> GeneratorFormat =
        DataFormat.CreateInProcessFormat<GeneratorDrag>("oak-generator");

    /// <summary>Create generated content on the destination video track.</summary>
    private void DropGenerator(VideoGenerator kind, ulong track, long start)
    {
        if (selected is not { } seq) throw new InvalidOperationException(Labels.Select);
        EnsureApplied();
        transport.Stop();
        var end = checked(start + EditorSession.GeneratorFrames(seq.FrameRate));
        Change(() => document.PlaceGenerator(seq.Id, track, start, end, kind));
    }

    private void ExternalFiles(DragEventArgs e, bool drop, TimelineTrack? track = null, long frame = 0, bool onTimeline = false, Folder? destination = null)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        bool valid = !picking && document != null && (e.DragEffects & DragDropEffects.Copy) != 0 &&
            (!onTimeline || selected == null || track is { Locked: false, Media: not TrackMedia.Subtitle });
        e.Handled = true;
        e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        if (drop && valid && document != null) Try(() =>
        {
            var files = e.DataTransfer.TryGetFiles() ?? throw new IOException(Labels.LocalOnly);
            var paths = files.Select(file => (file is IStorageFile || (!onTimeline && file is IStorageFolder))
                ? file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly)
                : throw new IOException(Labels.LocalOnly)).ToArray();
            _ = ImportFiles(paths, track, frame, !onTimeline && paths.Any(Directory.Exists), onTimeline && selected == null, destination);
        });
    }

    /// <summary>Initialize a sequence when dropping onto an empty timeline.</summary>
    private void CreateOnDrop(Footage[] sources, string[] paths)
    {
        if (selected != null) throw new InvalidOperationException(Labels.Pending);
        Change(() => selection = document.CreateFromMedia(timeline.MatchSource.IsChecked == true,
            sources, paths, (bins.SelectedItem as Folder)?.Id, paths.Length == 0 ? sourceViewer.SourceSelection : null));
    }

    /// <summary>Install media drop handling for this target.</summary>
    private void AcceptMedia()
    {
        timeline.MatchSource.Content = Labels.Translate("ui.MediaBrowser.match_source_resolution_and_frame_rate", "Match source resolution and frame rate");
        ToolTip.SetTip(timeline.MatchSource, Labels.Translate("ui.MediaBrowser.use_the_first_video_audio_only", "Use the first video. Audio-only or unchecked uses 1920 × 1080 at 30 fps."));
        timeline.EmptyDrop.Child = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8, Children = {
                new TextBlock { Text = Labels.Translate("ui.MediaBrowser.drop_media_here_to_create_a", "Drop media here to create a sequence"), FontWeight = FontWeight.SemiBold },
                timeline.MatchSource, ActionButton(Labels.Create, NewSequenceDialog)
            }
        };
        DragDrop.SetAllowDrop(timeline.EmptyDrop, true);
        DragDrop.AddDragOverHandler(timeline.EmptyDrop, (_, e) => Handle(e, false));
        DragDrop.AddDropHandler(timeline.EmptyDrop, (_, e) => Handle(e, true));
        DragDrop.SetAllowDrop(timeline.DropSurface, true);
        timeline.DropSurface.AddHandler(DragDrop.DragLeaveEvent, (_, _) => timeline.ShowTransitionTarget(null));
        // Route the drop according to its payload kind.
        void Handle(DragEventArgs e, bool drop)
        {
            var data = e.DataTransfer.TryGetValue(MediaFormat);
            if (selected == null)
            {
                if (e.DataTransfer.Contains(DataFormat.File)) { ExternalFiles(e, drop, onTimeline: true); return; }
                bool create = !picking && data?.Owner == this && ReferenceEquals(data.Document, document) &&
                    data.Sources.Length > 0 && (e.DragEffects & DragDropEffects.Copy) != 0;
                e.DragEffects = create ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                if (drop && create) Try(() => CreateOnDrop(data!.Sources, []));
                return;
            }
            var point = e.GetPosition(timeline.DropSurface);
            var track = timeline.TrackAt(point);
            if (e.DataTransfer.Contains(DataFormat.File))
            {
                ExternalFiles(e, drop, track, timeline.FrameAt(point.X), true);
                return;
            }
            if (e.DataTransfer.TryGetValue(SceneFormat) is { } scene)
            {
                bool allowed = !picking && scene.Document == document && scene.Keys.Length == 1 &&
                    track is { Locked: false, Media: TrackMedia.Video } && (e.DragEffects & DragDropEffects.Copy) != 0;
                e.DragEffects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                if (drop && allowed) Try(() => Change(() =>
                    document.PlaceComposition(selected.Value, timeline.FrameAt(point.X), scene.Keys[0], track!.Id)));
                return;
            }
            if (e.DataTransfer.TryGetValue(SequenceFormat) is { } sequence)
            {
                bool allowed = sequence.Owner == this && ReferenceEquals(sequence.Document, document) &&
                    selected is { } seq && seq.Id != sequence.SourceId &&
                    track is { Locked: false, Media: TrackMedia.Video } && (e.DragEffects & DragDropEffects.Copy) != 0;
                e.DragEffects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                if (drop && allowed) Try(() => DropSequence(sequence.SourceId, track!, timeline.FrameAt(point.X)));
                return;
            }
            if (e.DataTransfer.TryGetValue(TransitionFormat) is { } transition)
            {
                var edge = transition.Owner == this && !picking && (e.DragEffects & DragDropEffects.Copy) != 0
                    ? timeline.TransitionTarget(track, point.X) : null;
                timeline.ShowTransitionTarget(drop ? null : edge);
                e.DragEffects = edge.HasValue ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                if (drop && edge is { } target)
                    Try(() => AddTimelineTransition(target.Clip, target.Head, transition.Style));
                return;
            }
            if (e.DataTransfer.TryGetValue(GeneratorFormat) is { } generator)
            {
                bool allowed = generator.Owner == this && selected != null &&
                    track is { Locked: false, Media: TrackMedia.Video } && (e.DragEffects & DragDropEffects.Copy) != 0;
                e.DragEffects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                if (drop && allowed) Try(() => DropGenerator(generator.Kind, track!.Id, timeline.FrameAt(point.X)));
                return;
            }
            bool valid = data?.Owner == this && ReferenceEquals(data.Document, document) &&
                CanDropMedia(track, data.Sources) && (e.DragEffects & DragDropEffects.Copy) != 0;
            e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            if (drop && valid) Try(() => PlaceSelection(data!.Sources, track!.Id, timeline.FrameAt(point.X)));
        }
        DragDrop.AddDragOverHandler(timeline.DropSurface, (_, e) => Handle(e, false));
        DragDrop.AddDropHandler(timeline.DropSurface, (_, e) => Handle(e, true));
    }

    /// <summary>Stop background browser work before changing projects.</summary>
    private void StopBrowser()
    {
        drawnDocument = null;
        posterRequest?.Cancel();
        foreach (var (_, image) in posters)
        {
            var old = image.Source as WriteableBitmap;
            image.Source = null;
            old?.Dispose();
        }
        posters.Clear();
    }

    /// <summary>Update posters for the current browser contents.</summary>
    private void RefreshPosters()
    {
        posterRequest?.Cancel();
        if (!mediaScroll.IsEffectivelyVisible || posters.Count == 0 || windowClosed) return;
        posterRequest = new();
        _ = LoadPosters(posterRequest);
    }

    /// <summary>Load thumbnails without applying stale results to replacement entries.</summary>
    private async Task LoadPosters(CancellationTokenSource owner)
    {
        var token = owner.Token;
        try
        {
            await Task.Delay(80, token);
            foreach (var (source, image) in posters.ToArray())
            {
                token.ThrowIfCancellationRequested();
                var point = image.TranslatePoint(default, mediaScroll);
                if (point == null || point.Value.Y < -80 || point.Value.Y > mediaScroll.Bounds.Height)
                {
                    var old = image.Source as WriteableBitmap;
                    image.Source = null;
                    old?.Dispose();
                    continue;
                }
                if (image.Source != null) continue;
                var video = new VideoSource(source.Id, source.Path, new(0, 1), source.Width, source.Height);
                double scale = Math.Min(220d / source.Width, 130d / source.Height);
                try
                {
                    var frame = await document.ThumbnailAsync(video, Math.Max(1, (int)(source.Width * scale)),
                        Math.Max(1, (int)(source.Height * scale)), token);
                    token.ThrowIfCancellationRequested();
                    image.Source = ThumbnailLayer.Create(frame);
                }
                catch (InvalidDataException) when (!token.IsCancellationRequested) { continue; }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
        finally
        {
            if (posterRequest == owner) posterRequest = null;
            owner.Dispose();
        }
    }
}
