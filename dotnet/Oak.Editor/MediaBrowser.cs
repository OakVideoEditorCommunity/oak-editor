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
    private readonly TextBox mediaSearch = new() { PlaceholderText = Labels.SearchMedia };
    private readonly ComboBox bins = new() { IsVisible = false };
    private readonly Grid binNavigation = new() { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 2 };
    private readonly Button binParent = new();
    private readonly StackPanel binBreadcrumbs = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer binPathScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly ScrollViewer mediaScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly WrapPanel mediaActions = new();
    private readonly TextBlock mediaCount = new() { Foreground = Brushes.Silver, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock browserProjectName = new()
    {
        FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    private Panel rows = new StackPanel();
    private Button listMode = null!, gridMode = null!;
    private bool gridMedia = App.Defaults.Grid, loadingBins;
    private ulong? chosenMedia, chosenSequence, chosenFolder;
    private ProjectDocument? drawnDocument;
    private ulong? drawnSequence;
    private IReadOnlyList<Sequence> binSequences = [];
    private IReadOnlyList<Footage> binSources = [];
    private sealed record Folder(ulong? Id, string Name)
    {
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

    private Control BuildBrowser()
    {
        ContextMenu ProjectMenu() => new() { Items = {
            Item(Labels.Translate("ui.MediaBrowser.rename_project", "Rename project"), RenameProject),
            Item(Labels.Translate("ui.MediaBrowser.project_properties", "Project properties"), EditProjectSettings),
        } };
        var projectHeader = new Border
        {
            Background = Panels.Surface,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 3),
            Child = browserProjectName
        };
        projectHeader.ContextMenu = ProjectMenu();

        listMode = ActionButton(Labels.ListView, () => SetBrowser(false));
        gridMode = ActionButton(Labels.GridView, () => SetBrowser(true));
        var tools = new WrapPanel { Children = {
            ActionButton(Labels.Import, () => Pick(Operation.Import), "Ctrl+I"),
            ActionButton(Labels.Create, NewSequenceDialog),
            ActionButton(Labels.Translate("ui.MediaBrowser.new_folder", "New folder"), NewBinFolder),
            ActionButton(Labels.SaveCopy, () => Pick(Operation.Save), "Ctrl+Shift+S"), listMode, gridMode, mediaCount } };
        AutomationProperties.SetName(mediaSearch, Labels.SearchMedia);
        mediaSearch.TextChanged += (_, _) => Try(DrawBrowser);
        bins.SelectionChanged += (_, _) => { if (!loadingBins) Try(DrawBrowser); };
        mediaScroll.ScrollChanged += (_, _) => RefreshPosters();
        var top = new StackPanel { Spacing = 4, Children = { projectHeader, tools, BuildBinNavigation(), mediaSearch } };
        var bottom = mediaActions;
        mediaScroll.ContextMenu = new ContextMenu { Items = {
            Item(Labels.Create, NewSequenceDialog),
            Item(Labels.Translate("ui.MediaBrowser.new_folder", "New folder"), NewBinFolder),
            Item(Labels.Import, () => Pick(Operation.Import)),
            Item(Labels.SelectAll, () => SelectAllMedia(true)),
            Item(Labels.SelectNone, () => SelectAllMedia(false)),
            Item(Labels.CreateCameras, CreateCameras),
            Item(Labels.Translate("ui.MediaBrowser.rename_project", "Rename project"), RenameProject),
            Item(Labels.Translate("ui.MediaBrowser.project_properties", "Project properties"), EditProjectSettings),
        } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        var panel = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(6), Children = { top, bottom, mediaScroll } };
        DragDrop.SetAllowDrop(panel, true);
        DragDrop.AddDragOverHandler(panel, (_, e) => ExternalFiles(e, false));
        DragDrop.AddDropHandler(panel, (_, e) => ExternalFiles(e, true));
        return panel;
    }

    private void ReloadBrowser(IReadOnlyList<Sequence> sequences, IReadOnlyList<Footage> sources)
    {
        var nextEntries = document.BinEntries;
        // Timeline edits change the document revision without changing the bin.
        // Keep the live buttons, menus, scroll position and pending poster jobs.
        // Compare full values in display order because handlers capture records.
        if (ReferenceEquals(drawnDocument, document) && drawnSequence == selection &&
            binSequences.SequenceEqual(sequences) && binSources.SequenceEqual(sources) &&
            entries.SequenceEqual(nextEntries))
        {
            browserProjectName.Text = document.ProjectName;
            // Restoring journal history clears selection outside the browser.
            if (chosenMedia.HasValue && !mediaSelection.Contains(chosenMedia.Value))
                RefreshSelection();
            else
                UpdateProxyButtons();
            return;
        }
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

    private void SetBrowser(bool grid)
    {
        gridMedia = grid;
        DrawBrowser();
    }

    private void DrawBrowser()
    {
        StopBrowser();
        browserProjectName.Text = document?.ProjectName ?? "";
        mediaButtons.Clear();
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
            chosenFolder = null;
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
        if (chosenFolder is ulong selectedFolder && !folderButtons.ContainsKey(selectedFolder)) chosenFolder = null;
        foreach (var seq in binSequences.Where(s => Match(s.Id, s.Name)))
        {
            void OpenSequence()
            {
                EnsureApplied();
                Fill(seq);
                DrawBrowser();
                status.Text = $"{Labels.Editing}   {seq.Name}";
            }
            var entry = MediaEntry(seq.Name, "▤", $"{seq.Width} × {seq.Height}", () =>
            {
                mediaSelection.Clear();
                chosenFolder = null;
                chosenSequence = seq.Id;
                RefreshSelection();
            }, out var symbol);
            WireMediaActivation(entry, OpenSequence);
            WireDrag(entry, () => DataTransferItem.Create(SequenceFormat,
                new SequenceDrag(this, document!, seq.Id)));
            ToolTip.SetTip(entry, $"{seq.Name} · {seq.FrameRate.Numerator}/{seq.FrameRate.Denominator} fps");
            entry.ContextMenu = new ContextMenu { Items = {
                Item(Labels.Translate("ui.AssistantSessions.rename", "Rename"), () => RenameSequence(seq)),
                Item(Labels.Properties, () => EditSequenceProperties(seq)),
                MoveEntryMenu(() => [seq.Id]),
                Item(Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project"), () => RequestRemoveEntries([seq.Id]))
            } };
            sequenceButtons.Add(seq.Id, entry);
            sequenceSymbols.Add(seq.Id, symbol);
            rows.Children.Add(entry);
        }
        foreach (var item in binSources)
        {
            string name = Path.GetFileName(item.Path);
            if (!Match(item.Id, name)) continue;
            var modifiers = KeyModifiers.None;
            var entry = MediaEntry(name, item.Width > 0 ? "▶" : "♫", item.Width > 0 ?
                $"{item.Width} × {item.Height}" : Path.GetExtension(name), () => SelectMedia(item, modifiers), out _, item);
            entry.AddHandler(PointerPressedEvent, (_, e) =>
            {
                modifiers = e.KeyModifiers;
                if (e.GetCurrentPoint(entry).Properties.IsRightButtonPressed && !mediaSelection.Contains(item.Id))
                    ChooseMedia(item);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            entry.KeyDown += (_, e) => modifiers = e.KeyModifiers;
            entry.ContextMenu = new ContextMenu { Items = {
                Item(Labels.OpenMedia, () => ShowSource(item)),
                Item(Labels.Translate("ui.MediaBrowser.append_selection", "Append selection"), AppendSelectedMedia),
                Item(Labels.SelectAll, () => SelectAllMedia(true)),
                Item(Labels.SelectNone, () => SelectAllMedia(false)),
                Item(Labels.CreateCameras, CreateCameras),
                MoveEntryMenu(() => BrowserMediaTargets(item.Id, mediaSelection, binSources.Select(source => source.Id))),
                Item(Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project"), () => RequestMediaRemoval(item.Id))
            } };
            if (item.HasAudio) entry.ContextMenu.Items.Add(Item(Labels.Translate("ui.MediaBrowser.audio_channels", "Audio channels…"), () => EditChannels(item)));
            WireDrag(entry, () =>
            {
                if (!mediaSelection.Contains(item.Id)) SelectMedia(item, modifiers);
                return DataTransferItem.Create(MediaFormat, new MediaDrag(this, document!, SelectedSources()));
            });
            WireMediaActivation(entry, () => ShowSource(item));
            ToolTip.SetTip(entry, item.Path);
            mediaButtons.Add(item.Id, entry);
            rows.Children.Add(entry);
        }
        mediaCount.Text = $"  {rows.Children.Count}";
        if (chosenSequence is ulong prior && !sequenceButtons.ContainsKey(prior)) chosenSequence = null;
        mediaSelection.IntersectWith(mediaButtons.Keys);
        RefreshSelection();
        RefreshPosters();
        drawnDocument = document;
        drawnSequence = selection;
    }

    private void WireMediaActivation(Button entry, Action open)
    {
        // Buttons handle pointer events themselves. Observe the second click
        // in the tunnel and let a drag cancel activation before release.
        IPointer? pending = null;
        Point origin = default;
        entry.AddHandler(PointerPressedEvent, (_, e) =>
        {
            pending = e.ClickCount == 2 && e.GetCurrentPoint(entry).Properties.IsLeftButtonPressed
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

    private IBrush MediaSymbolBrush(bool selected) => selected && !gridMedia ? Panels.OnAccent : Panels.Icon;

    private const string BinFolderIcon = "M0,3 H7 L9,5 H20 V18 H0 Z";

    private PathIcon FolderSymbol(bool selected = false) => new()
    {
        Data = StreamGeometry.Parse(BinFolderIcon),
        Foreground = MediaSymbolBrush(selected),
        Width = gridMedia ? 34 : 15,
        Height = gridMedia ? 25 : 11,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private Button MediaEntry(string name, string icon, string info, Action select, out TextBlock symbol,
        Footage? source = null, bool selected = false)
    {
        var entrySymbol = new TextBlock { Text = icon, Foreground = MediaSymbolBrush(selected),
            VerticalAlignment = VerticalAlignment.Center };
        symbol = entrySymbol;
        if (source is { } itemSource) mediaSymbols[itemSource.Id] = entrySymbol;
        return MediaEntry(name, entrySymbol, info, select, source, selected);
    }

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
    private sealed record MediaDrag(Workspace Owner, ProjectDocument Document, Footage[] Sources);
    private static readonly DataFormat<MediaDrag> MediaFormat = DataFormat.CreateInProcessFormat<MediaDrag>("oak-media");

    private Footage[] SelectedSources() => binSources.Where(f => mediaSelection.Contains(f.Id)).ToArray();

    private static bool CanDropMedia(TimelineTrack? track, IReadOnlyList<Footage> sources) =>
        track is { Locked: false, Media: not TrackMedia.Subtitle } && sources.Count > 0 &&
        sources.All(item => item.Width > 0 || item.HasAudio) &&
        sources.Any(item => track.Media == TrackMedia.Video ? item.Width > 0 : item.HasAudio);

    private static ulong[] BrowserMediaTargets(ulong target, HashSet<ulong> selection, IEnumerable<ulong> order)
    {
        bool selected = selection.Contains(target);
        return order.Where(id => selected ? selection.Contains(id) : id == target).ToArray();
    }

    private void RequestMediaRemoval(ulong id) =>
        RequestRemoveEntries(BrowserMediaTargets(id, mediaSelection, binSources.Select(item => item.Id)));

    private bool BrowserDelete(KeyEventArgs e)
    {
        if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None ||
            TextOrPickerHasFocus(e) || !mediaScroll.IsKeyboardFocusWithin) return false;
        foreach (var (id, button) in sequenceButtons)
            if (button.IsKeyboardFocusWithin)
            {
                Try(() => RequestRemoveEntries([id]));
                return true;
            }
        foreach (var (id, button) in mediaButtons)
            if (button.IsKeyboardFocusWithin)
            {
                Try(() => RequestMediaRemoval(id));
                return true;
            }
        return false;
    }

    private void ChooseMedia(Footage item) => SelectMedia(item, KeyModifiers.None);

    private void SelectMedia(Footage item, KeyModifiers modifiers)
    {
        chosenSequence = null;
        chosenFolder = null;
        var order = binSources.Where(f => mediaButtons.TryGetValue(f.Id, out var b) && b.IsEnabled).Select(f => f.Id).ToList();
        int from = chosenMedia.HasValue ? order.IndexOf(chosenMedia.Value) : -1, to = order.IndexOf(item.Id);
        if (modifiers.HasFlag(KeyModifiers.Shift) && from >= 0 && to >= 0)
        {
            if (!modifiers.HasFlag(KeyModifiers.Control)) mediaSelection.Clear();
            mediaSelection.UnionWith(order.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1));
        }
        else
        {
            BoxSelection.Update(mediaSelection, [item.Id], modifiers);
            chosenMedia = item.Id;
        }
        RefreshSelection();
    }

    private void SelectAllMedia(bool all)
    {
        mediaSelection.Clear();
        chosenSequence = null;
        chosenFolder = null;
        if (all) mediaSelection.UnionWith(mediaButtons.Where(pair => pair.Value.IsEnabled).Select(pair => pair.Key));
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        mediaCount.Text = mediaSelection.Count > 0 ? $"  {mediaSelection.Count}/{mediaButtons.Count}" : $"  {rows.Children.Count}";
        foreach (var (id, button) in folderButtons)
        {
            bool active = id == chosenFolder;
            ApplyMediaButtonStyle(button, active);
            if (folderSymbols.TryGetValue(id, out var symbol))
                symbol.Foreground = MediaSymbolBrush(active);
        }
        foreach (var (id, button) in sequenceButtons)
        {
            bool active = id == chosenSequence;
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
        if (mediaSelection.Count == 0) { chosenMedia = null; return; }
        if (!chosenMedia.HasValue || !mediaSelection.Contains(chosenMedia.Value)) chosenMedia = mediaSelection.First();
        var item = binSources.First(f => f.Id == chosenMedia.Value);
        if (!mediaButtons.TryGetValue(item.Id, out var current) || !current.IsEnabled) return;
        mediaActions.Children.Add(ActionButton(Labels.OpenMedia, () => ShowSource(item)));
        var append = ActionButton(mediaSelection.Count > 1 ? $"{Labels.Append} ({mediaSelection.Count})" :
            item.HasAudio ? item.Width > 0 ? Labels.AppendLinked : Labels.AppendAudio : Labels.Append, AppendSelectedMedia);
        append.IsEnabled = selected != null;
        mediaActions.Children.Add(append);
        if (item.Width > 0) mediaActions.Children.Add(ProxyButton(item.Id));
    }

    // The last displayable frame precedes the exclusive end of a source
    // edit. Preserve the insertion boundary only until the next seek.
    private long? editBoundary;
    private void EditSource(bool insert)
    {
        var seq = ActiveSequence;
        var item = document.Sources.FirstOrDefault(s => s.Id == sourceViewer.Id);
        if (item.Id == 0) throw new InvalidOperationException(Labels.Select);
        var tracks = document.Tracks(seq.Id);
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

    private void AppendSelectedMedia()
    {
        var items = SelectedSources();
        if (items.Length == 1) { AppendMedia(items[0]); return; }
        var seq = ActiveSequence;
        var first = document.Tracks(seq.Id).First(t => t.Index == 0 &&
            t.Media == (items.Any(i => i.Width > 0) ? TrackMedia.Video : TrackMedia.Audio));
        PlaceSelection(items, first.Id, FrameTime.Count(document.Length(seq.Id), seq.FrameRate));
    }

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

    private void DropGenerator(VideoGenerator kind, ulong track, long start)
    {
        if (selected is not { } seq) throw new InvalidOperationException(Labels.Select);
        EnsureApplied();
        transport.Stop();
        var end = checked(start + EditorSession.GeneratorFrames(seq.FrameRate));
        Change(() => document.PlaceGenerator(seq.Id, track, start, end, kind));
    }

    private void ImportFiles(string[] paths, TimelineTrack? target = null, long start = 0)
    {
        if (paths.Length == 0) return;
        Footage[] items = [];
        Change(() => items = document.ImportFiles(paths, (bins.SelectedItem as Folder)?.Id, selected, target?.Id, start));
        if (target == null && items.Length == 1) ShowSource(items[0]);
        status.Text = $"{Labels.Imported}   {items.Length}";
    }

    private void ExternalFiles(DragEventArgs e, bool drop, TimelineTrack? track = null, long frame = 0, bool onTimeline = false)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        bool valid = !picking && document != null && (e.DragEffects & DragDropEffects.Copy) != 0 &&
            (!onTimeline || selected == null || track is { Locked: false, Media: not TrackMedia.Subtitle });
        e.Handled = true;
        e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        if (drop && valid && document is { } project) Try(() =>
        {
            var files = e.DataTransfer.TryGetFiles() ?? throw new IOException(Labels.LocalOnly);
            var paths = files.Select(file => (file is IStorageFile || (!onTimeline && file is IStorageFolder))
                ? file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly)
                : throw new IOException(Labels.LocalOnly)).ToArray();
            if (!onTimeline && paths.Any(Directory.Exists))
            {
                var parent = (bins.SelectedItem as Folder)?.Id;
                (int Imported, int Skipped) result = default;
                Change(() => result = project.ImportTree(paths, parent));
                status.Text = $"{Labels.Imported}   {result.Imported}";
                if (result.Skipped > 0)
                    status.Text += Labels.Format("avalonia.ImportSkipped", " · Skipped {0}", result.Skipped);
                return;
            }
            if (onTimeline && selected == null) CreateOnDrop([], paths);
            else ImportFiles(paths, track, frame);
        });
    }

    private void CreateOnDrop(Footage[] sources, string[] paths)
    {
        if (selected != null) throw new InvalidOperationException(Labels.Pending);
        Change(() => selection = document.CreateFromMedia(timeline.MatchSource.IsChecked == true,
            sources, paths, (bins.SelectedItem as Folder)?.Id, paths.Length == 0 ? sourceViewer.SourceSelection : null));
    }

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

    private void RefreshPosters()
    {
        posterRequest?.Cancel();
        if (!mediaScroll.IsEffectivelyVisible || posters.Count == 0 || windowClosed) return;
        posterRequest = new();
        _ = LoadPosters(posterRequest);
    }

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
