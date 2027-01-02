using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private readonly ComboBox effectKind = new()
    {
        ItemsSource = new[] { Labels.AllEffects, Labels.VideoEffects, Labels.AudioEffects, Labels.CaptionEffects, "OpenFX", TransitionGroup },
        SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly TextBlock captionTitle = new() { Text = Labels.CaptionEffects };
    private readonly List<Button> captionButtons = [];
    private Control? pluginPrompt;
    private readonly TextBox effectSearch = new() { PlaceholderText = Labels.Effects };
    private readonly HashSet<ulong> collapsedEffects = [];
    private readonly Dictionary<ulong, Action> expandEffect = [];
    private readonly Dictionary<ulong, Button> effectHeaders = [];
    private Button? selectedEffectItem;
    private readonly StackPanel effectLibrary = new() { Spacing = 4 };
    private readonly ScrollViewer effectLibraryScroll = new()
    {
        Padding = new Thickness(10, 4, 10, 10),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly StackPanel effectStack = new() { Spacing = 6 };
    private readonly Canvas nodeCanvas = new() { Background = Panels.GraphCanvas };
    private Panels lower = null!;
    private ulong? inspectedClip;
    private EffectGraph? graph;
    private AudioChain? audioChain;
    private readonly TextBlock audioTitle = new() { Text = Labels.AudioEffects };
    private readonly TextBlock videoTitle = new() { Text = Labels.VideoEffects };
    private Button? outputButton;
    private ulong? outputNode;

    /// <summary>Apply workspace colors to the node graph.</summary>
    private void ApplyGraphTheme()
    {
        nodeCanvas.Background = Panels.GraphCanvas;
        dragWire.Stroke = Panels.Text;
        foreach (var item in effectLibrary.Children.OfType<Button>().Where(b => b.Classes.Contains("effect-item")))
            ApplyMediaButtonStyle(item, ReferenceEquals(item, selectedEffectItem));
        RefreshGraph(keepOverlay: true);
    }

    /// <summary>End color sampling and clear stale effect selection when changing clips.</summary>
    private void Inspect(ulong? id)
    {
        EndEyedropper(false);
        if (inspectedClip != id) ClearEffectSelection();
        inspectedClip = id;
        RefreshGraph();
        if (graph != null || audioChain != null || timeline.SelectedTransition != null) right.Select(0);
        if (graph is { } view && selectedEffect == null && !effectOverlaySuppressed && !view.Locked)
        {
            var generator = view.Nodes.Where(n => view.Chain.Contains(n.Id)).FirstOrDefault(n => n.Enabled &&
                n.Type is BuiltIn + "shape" or BuiltIn + "text2" or BuiltIn + "text3");
            if (generator != null && (generator.Type != BuiltIn + "text3" || document.Title(view)?.Node == generator.Id))
                SelectEffect(generator.Id);
        }
    }

    /// <summary>Remove the chosen mixer and refresh graph state.</summary>
    private Button RemoveMixer(EffectGraph view, GraphNode node)
    {
        bool wired = view.IsConnected(node.Id);
        var remove = ActionButton(Labels.DeleteEffect, () => Change(() => document.RemoveMixNode(view, node.Id)),
            wired ? Labels.DisconnectFirst : Labels.DeleteEffect);
        remove.Tag = ("remove", node.Id);
        remove.IsEnabled = !view.Locked && !wired;
        return remove;
    }

    /// <summary>Reconcile the graph and inspector with the current clip.</summary>
    private void RefreshGraph(bool keepOverlay = false)
    {
        if (!keepOverlay) sequenceViewer.EndOverlay();
        CancelGraphGesture();
        graph = null;
        titleMotion = null;
        audioChain = null;
        outputNode = null;
        outputButton = null;
        effectStack.Children.Clear();
        parameterTargets.Clear();
        quickTargets.Clear();
        expandEffect.Clear();
        effectHeaders.Clear();
        nodeCanvas.Children.Clear();
        nodeCanvas.Width = 800;
        nodeCanvas.Height = 240;
        if (selected is { } seq && inspectedClip is ulong clip)
        {
            var track = document.Tracks(seq.Id).SingleOrDefault(t => t.Blocks.Any(b => b.IsClip && b.Id == clip));
            if (track?.Media == TrackMedia.Video) graph = document.Graph(seq.Id, clip);
            else if (track?.Media == TrackMedia.Audio) audioChain = document.AudioEffects(seq.Id, clip);
            else inspectedClip = null;
        }
        else inspectedClip = null;
        if (graph == null || selectedEffect is ulong selectedId && !CanSelectOverlayNode(graph, selectedId))
            ClearEffectSelection();

        FilterEffects();
        if (inspectedClip == null && InspectTransition()) return;
        if (audioChain is { } chain)
        {
            DrawAudio(chain);
            return;
        }
        if (graph is not { } view)
        {
            effectStack.Children.Add(new TextBlock { Text = Labels.ChooseClip, TextWrapping = TextWrapping.Wrap });
            nodeCanvas.Children.Add(new TextBlock { Text = Labels.ChooseClip, Margin = new Thickness(20) });
            return;
        }
        var nodes = view.Nodes.ToDictionary(n => n.Id);
        var host = nodes[view.Clip];
        string hostTitle = host.Type == BuiltIn + "adjustment" && host.Label is "" or "Adjustment Layer"
            ? Labels.AdjustmentLayer : host.Label;
        effectStack.Children.Add(new TextBlock { Text = hostTitle, FontWeight = FontWeight.Bold });
        if (document.Title(view) is { } text)
        {
            var edit = ActionButton(Labels.EditTextClip, () => TextDialog(view, text.Text));
            edit.IsEnabled = !view.Locked;
            var controls = ActionButton(Labels.Overlay, () => ToggleEffectOverlay(view, nodes[text.Node]), Labels.OverlayHelp);
            controls.IsEnabled = !view.Locked;
            effectStack.Children.Add(Row(edit, controls));
            parameterTargets[text.Node] = edit;
            AddParameters(view, nodes[text.Node]);
            FilterEffects();
        }
        foreach (var id in view.Effects)
        {
            var node = nodes[id];
            var fields = new StackPanel { Spacing = 4, Margin = new Thickness(8, 0, 0, 6) };
            var heading = new Button { Tag = id };
            ToolTip.SetTip(heading, node.Type);
            heading.Click += (_, _) =>
            {
                SelectEffect(id);
                if (!collapsedEffects.Add(id)) collapsedEffects.Remove(id);
                ExpandEffect(id);
            };
            heading.HorizontalAlignment = HorizontalAlignment.Stretch;
            heading.HorizontalContentAlignment = HorizontalAlignment.Left;
            heading.Background = selectedEffect == id ? Panels.Accent : Panels.Header;
            heading.Foreground = selectedEffect == id ? Brushes.White : Panels.Text;
            effectHeaders[id] = heading;
            expandEffect[id] = () => { collapsedEffects.Remove(id); ExpandEffect(id); };
            var actions = EffectActions(view, node);
            DockPanel.SetDock(actions, Dock.Right);
            effectStack.Children.Add(new DockPanel { Children = { actions, heading } });
            effectStack.Children.Add(fields);
            AddParameters(view, node, fields);
            ExpandEffect(id);
            // Restore the parameter row visibility from the saved collapse state.
            void ExpandEffect(ulong key)
            {
                fields.IsVisible = !collapsedEffects.Contains(key);
                heading.Content = (fields.IsVisible ? "▾  " : "▸  ") + Labels.EffectName(node.Type, node.Label);
            }
        }
        if (view.OffStack.Count > 0)
        {
            effectStack.Children.Add(new Separator());
            effectStack.Children.Add(new TextBlock { Text = Labels.OffStack, FontWeight = FontWeight.Bold });
            foreach (ulong id in view.OffStack)
            {
                var node = nodes[id];
                effectStack.Children.Add(new TextBlock { Text = $"{Labels.EffectName(node.Type, node.Label)}  #{id}" });
                if (node.CanStack) effectStack.Children.Add(EffectActions(view, node));
                else if (node.Type is EditorSession.Dissolve or EditorSession.KeyMix)
                    effectStack.Children.Add(RemoveMixer(view, node));
                AddParameters(view, node);
            }
        }
        DrawGraph(view, nodes);
    }

    /// <summary>Build actions scoped to one effect instance.</summary>
    private StackPanel EffectActions(EffectGraph view, GraphNode node)
    {
        int index = view.Effects.ToList().IndexOf(node.Id);
        // Bind the action to this row before the stack can change.
        Button Action(string glyph, string hint, EditOperation op, int destination = 0)
        {
            var b = ActionButton(glyph, () => ChangeVideoEffect(() =>
                document.ChangeEffect(view, node.Id, op, destination, !node.Enabled)), hint);
            Avalonia.Automation.AutomationProperties.SetName(b, hint);
            b.IsEnabled = !view.Locked && (op == EditOperation.EffectSetEnabled ||
                (destination >= 0 && destination < view.Effects.Count));
            b.Padding = new Thickness(8, 2);
            return b;
        }
        if (index < 0)
            return Row(Action(node.Enabled ? "●" : "○", node.Enabled ? Labels.Bypass : Labels.Activate,
                EditOperation.EffectSetEnabled));
        var row = Row(Action(node.Enabled ? "●" : "○", node.Enabled ? Labels.Bypass : Labels.Activate, EditOperation.EffectSetEnabled),
            Action("↑", Labels.Earlier, EditOperation.EffectMove, index - 1),
            Action("↓", Labels.Later, EditOperation.EffectMove, index + 1),
            Action("×", Labels.DeleteEffect, EditOperation.EffectRemove));
        if (HasHandles(node.Type) || EditorSession.OpenFxEnabled && EditorSession.VideoEffects().Any(t => t.Id == node.Type && t.OpenFx))
        {
            var controls = ActionButton(Labels.Overlay, () => ToggleEffectOverlay(view, node), Labels.OverlayHelp);
            controls.Tag = node.Id;
            controls.IsEnabled = node.Enabled && !view.Locked;
            row.Children.Add(controls);
        }
        return row;
    }

    private readonly List<(Button Header, string Label, List<Button> Items)> videoGroups = [];
    private readonly HashSet<Button> foldedGroups = [];
    private readonly HashSet<Button> expandedGroups = [];
    private readonly List<Button> audioButtons = [];
    private OpenFxGroup? openFxRoot;

    private sealed class OpenFxGroup
    {
        /// <summary>Build the group header and derive indentation from its parent.</summary>
        internal OpenFxGroup(string label, OpenFxGroup? parent)
        {
            Label = label;
            Depth = parent == null ? 0 : parent.Depth + 1;
            Header = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(Depth * 16, 0, 0, 0)
            };
        }

        internal string Label { get; }
        internal int Depth { get; }
        internal Button Header { get; }
        internal Dictionary<string, OpenFxGroup> Children { get; } = new(StringComparer.Ordinal);
        internal List<Button> Items { get; } = [];
    }

    /// <summary>Read the current fold state for this group.</summary>
    private bool EffectGroupFolded(Button header, bool available) =>
        foldedGroups.Contains(header) || !expandedGroups.Contains(header) && !available;

    /// <summary>Toggle visibility without changing effect enablement.</summary>
    private void ToggleEffectGroup(Button header, bool available)
    {
        bool folded = EffectGroupFolded(header, available);
        foldedGroups.Remove(header);
        expandedGroups.Remove(header);
        if (folded) expandedGroups.Add(header);
        else foldedGroups.Add(header);
        FilterEffects();
    }

    /// <summary>Enumerate plug-ins available to the current host.</summary>
    private bool AvailableOpenFx(OpenFxGroup group) =>
        graph is { Locked: false } && (group.Items.Count > 0 || group.Children.Values.Any(AvailableOpenFx));

    /// <summary>Filter library entries against category and search text.</summary>
    private void FilterEffects()
    {
        string query = effectSearch.Text?.Trim() ?? "";
        // Match an entry against the active query.
        bool Match(string name) => name.Contains(query, StringComparison.OrdinalIgnoreCase);
        int kind = effectKind.SelectedIndex;
        if (pluginPrompt != null) pluginPrompt.IsVisible = kind is 0 or 4;
        foreach (var button in captionButtons)
        {
            button.IsVisible = kind is 0 or 3 && Match((string)button.Content!);
            button.IsEnabled = CanApplyTitleMotion || CanApplyCueMotion;
        }
        captionTitle.IsVisible = captionButtons.Any(b => b.IsVisible);
        foreach (var button in audioButtons)
        {
            button.IsVisible = kind is 0 or 2 && Match((string)button.Content!);
            button.IsEnabled = audioChain is { Locked: false };
        }
        audioTitle.IsVisible = audioButtons.Any(b => b.IsVisible);
        foreach (var (header, label, items) in videoGroups)
        {
            header.IsVisible = false;
            foreach (var button in items)
            {
                bool show = (kind is 0 or 1 || kind == 4 && label == "OpenFX" || kind == 5 && button.Tag is TransitionStyle) && (Match(label) || Match((string)button.Content!));
                if (show) header.IsVisible = true;
                button.IsVisible = show;
                button.IsEnabled = button.Tag is VideoGenerator or TransitionStyle ? selected != null : graph is { Locked: false };
            }
            bool folded = query.Length == 0 && EffectGroupFolded(header, items.Any(b => b.IsEnabled));
            header.Content = (folded ? "▸  " : "▾  ") + label;
            header.IsEnabled = query.Length == 0;
            if (folded)
                foreach (var button in items) button.IsVisible = false;
        }
        if (openFxRoot is { } root) FilterOpenFx(root, false, kind is 0 or 1 or 4);
        videoTitle.IsVisible = videoGroups.Any(group => group.Header.IsVisible) || openFxRoot?.Header.IsVisible == true;

        // Apply the library filter to plug-in entries.
        bool FilterOpenFx(OpenFxGroup group, bool parentMatch, bool parentVisible)
        {
            bool match = parentMatch || Match(group.Label);
            bool folded = query.Length == 0 && EffectGroupFolded(group.Header, AvailableOpenFx(group));
            bool childrenVisible = parentVisible && !folded;
            bool any = match;
            foreach (var button in group.Items)
            {
                bool show = match || Match((string)button.Content!);
                button.IsVisible = childrenVisible && show;
                button.IsEnabled = graph is { Locked: false };
                any |= show;
            }
            foreach (var child in group.Children.Values)
                any |= FilterOpenFx(child, match, childrenVisible);
            group.Header.Content = (folded ? "▸  " : "▾  ") + group.Label;
            group.Header.IsEnabled = query.Length == 0;
            group.Header.IsVisible = parentVisible && any;
            return any;
        }
    }

    /// <summary>Apply a motion preset to the editing target.</summary>
    private void ApplyMotion(CaptionMotion motion)
    {
        if (CanApplyTitleMotion)
        {
            ApplyTitleMotion(motion);
            return;
        }
        if (!CanApplyCueMotion || selected is not { } seq || originalCue is not { } cue) return;
        var before = document.ReadCaptions(seq.Id);
        int index = Enumerable.Range(0, before.Tracks.Count).Single(i => before.Tracks[i].Cues.Any(c => c.Id == cue.Id));
        var style = before.Style(index, cue.Id) with { Motion = motion, Bypass = false };
        Change(() => document.ReplaceCaptions(seq.Id, before, before.SetStyle(index, cue.Id, style)));
        OpenCaption(cue.Id);
    }

    private Button launchPlugins = null!;
    /// <summary>Create the button that requests trust before enabling OpenFX plug-ins.</summary>
    private Button RetryPluginButton()
    {
        var button = ActionButton(Labels.TrustPlugins, () =>
        {
            var dialog = new Oak.Views.EffectsWarningView { DataContext = new Oak.Views.DialogHeading("OpenFX") };
            dialog.Message2.Text = Labels.PluginNote;
            dialog.Fields.Children.Insert(1, ActionButton(Labels.TrustPlugins, () => _ = RetryAsync()));
            async Task RetryAsync()
            {
                dialog.Close();
                if (!await ProbeAll() || windowClosed || !App.CanRetryOpenFx) return;
                Try(() =>
                {
                    transport.Stop();
                    if (exports.Count > 0 || document != null && document.PreviewPending) throw new InvalidOperationException(Labels.Reading);
                    int count = App.EnablePlugins();
                    status.Text = $"OpenFX · {count}";
                    launchPlugins.IsVisible = false;
                    if (document == null) return;
                    StartPluginTimer();
                    pluginDuration = document.PublishOpenFxProject(selected?.Id);
                    BuildEffectItems();
                    if (effectsView is { } fx)
                    {
                        fx.Model.LoadPlugins();
                        effectsBrowser!.SetCatalog(fx.Catalog());
                        fx.PopulateEffects(workspaceMenu!.EffectCommands);
                        foreach (var menu in new[] { fx.LayerList.ContextMenu!, fx.Tracks.ContextMenu! })
                            fx.PopulateEffects(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "Effects")));
                    }
                });
            }
            _ = dialog.ShowDialog(this);
        });
        button.Content = new TextBlock { Text = Labels.TrustPlugins, TextWrapping = TextWrapping.Wrap };
        return button;
    }

    /// <summary>Keep filtering controls outside the scrolling effect list.</summary>
    private DockPanel EffectLibrary()
    {
        Avalonia.Automation.AutomationProperties.SetName(effectSearch, Labels.Effects);
        effectSearch.TextChanged += (_, _) => FilterEffects();
        effectKind.SelectionChanged += (_, _) => FilterEffects();
        BuildEffectItems();
        var header = new StackPanel
        {
            Margin = new Thickness(10, 10, 10, 0), Spacing = 4,
            Children = { effectKind, effectSearch }
        };
        DockPanel.SetDock(header, Dock.Top);
        effectLibraryScroll.Content = effectLibrary;
        return new DockPanel { Children = { header, effectLibraryScroll } };
    }

    /// <summary>Rebuild categorized entries and discard references to old buttons.</summary>
    private void BuildEffectItems()
    {
        effectLibrary.Children.Clear();
        selectedEffectItem = null;
        audioButtons.Clear();
        captionButtons.Clear();
        videoGroups.Clear();
        foldedGroups.Clear();
        expandedGroups.Clear();
        openFxRoot = null;
        pluginPrompt = null;
        if (App.CanRetryOpenFx) pluginPrompt = RetryPluginButton();
        else if (EditorSession.OpenFxEnabled && !EditorSession.VideoEffects().Any(t => t.OpenFx))
            pluginPrompt = new TextBlock { Text = Labels.EmptyPlugins, TextWrapping = TextWrapping.Wrap };
        if (pluginPrompt != null) effectLibrary.Children.Add(pluginPrompt);
        effectLibrary.Children.Add(captionTitle);
        foreach (var motion in Enum.GetValues<CaptionMotion>())
        {
            var preset = EffectItemButton(Labels.Motions[(int)motion], () => ApplyMotion(motion), Labels.CaptionStyle);
            preset.HorizontalAlignment = HorizontalAlignment.Stretch;
            WireEffectDrag(preset, () => ApplyMotion(motion), caption: true);
            preset.Tag = motion;
            captionButtons.Add(preset);
            effectLibrary.Children.Add(preset);
        }
        effectLibrary.Children.Add(audioTitle);
        foreach (var id in AudioChain.Types) audioButtons.Add(Add(new(id, Labels.AudioName(id)), true));
        effectLibrary.Children.Add(videoTitle);
        var transitions = new List<Button>();
        AddGroup(TransitionGroup, transitions);
        foreach (var style in Enum.GetValues<TransitionStyle>())
        {
            var button = EffectItemButton(TransitionLabels.Name(style), () => ApplyLibraryTransition(style), TransitionHint);
            button.Tag = style;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            WireDrag(button, () => DataTransferItem.Create(TransitionFormat, new TransitionDrag(this, style)));
            transitions.Add(button);
            effectLibrary.Children.Add(button);
        }
        var generators = new List<Button>();
        AddGroup(Labels.EffectGroup(EffectCategory.Generator), generators);
        foreach (var kind in Enum.GetValues<VideoGenerator>())
        {
            var button = EffectItemButton(GeneratorLabel(kind), () => TextDialog(null, "", kind));
            button.Tag = kind;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            WireDrag(button, () => DataTransferItem.Create(GeneratorFormat, new GeneratorDrag(this, kind)));
            generators.Add(button);
            effectLibrary.Children.Add(button);
        }
        int generatorInsert = effectLibrary.Children.Count;
        foreach (var group in EditorSession.VideoEffects().GroupBy(t => t.Category).OrderBy(g => g.Key))
        {
            if (group.Key == EffectCategory.OpenFx)
            {
                AddOpenFxGroups(group);
                continue;
            }
            if (group.Key == EffectCategory.Generator)
            {
                foreach (var type in group.OrderBy(t => t.Name))
                {
                    var button = Add(type, false, attach: false);
                    generators.Add(button);
                    effectLibrary.Children.Insert(generatorInsert++, button);
                }
                continue;
            }
            var buttons = new List<Button>();
            AddGroup(Labels.EffectGroup(group.Key), buttons);
            buttons.AddRange(group.OrderBy(t => t.Name).Select(t => Add(t, false)));
        }
        FilterEffects();

        // Collect related effects under one heading.
        void AddGroup(string name, List<Button> buttons)
        {
            var header = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };
            header.Click += (_, _) => ToggleEffectGroup(header, buttons.Any(b => b.IsEnabled));
            effectLibrary.Children.Add(header);
            videoGroups.Add((header, name, buttons));
        }

        // Build the nested OpenFX category tree.
        void AddOpenFxGroups(IEnumerable<EffectType> types)
        {
            var root = new OpenFxGroup("OpenFX", null);
            openFxRoot = root;
            WireOpenFxGroup(root);
            foreach (var type in types.OrderBy(t => Labels.EffectName(t.Id, t.Name), StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.Id, StringComparer.Ordinal))
            {
                string[] path = (type.OpenFxGroup ?? "").Split('/', 16,
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (path.Length == 0) path = [Labels.Translate("effect_library.group.ungrouped",
                    Labels.Chinese ? "未分组" : "Ungrouped")];
                var parent = root;
                foreach (var label in path)
                {
                    if (!parent.Children.TryGetValue(label, out var child))
                    {
                        child = new OpenFxGroup(label, parent);
                        parent.Children.Add(label, child);
                        WireOpenFxGroup(child);
                    }
                    parent = child;
                }
                var button = Add(type, false, attach: false);
                button.Margin = new Thickness((parent.Depth + 1) * 16, 0, 0, 0);
                parent.Items.Add(button);
            }
            AddOpenFxNode(root);
        }

        // Render one branch of the plug-in hierarchy.
        void AddOpenFxNode(OpenFxGroup group)
        {
            effectLibrary.Children.Add(group.Header);
            foreach (var button in group.Items) effectLibrary.Children.Add(button);
            foreach (var child in group.Children.Values.OrderBy(g => g.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.Label, StringComparer.Ordinal)) AddOpenFxNode(child);
        }

        // Bind disclosure state to the group header.
        void WireOpenFxGroup(OpenFxGroup group)
        {
            group.Header.Click += (_, _) => ToggleEffectGroup(group.Header, AvailableOpenFx(group));
        }

        // Register one entry in its group.
        Button Add(EffectType type, bool audio, bool attach = true)
        {
            // Dispatch the insertion to the audio chain or video graph.
            void Insert()
            {
                if (audio)
                {
                    if (audioChain is not { Locked: false } chain) throw new InvalidOperationException(Labels.ChooseClip);
                    ChangeAudio(() => document.AppendAudio(chain, type.Id));
                    return;
                }
                if (graph is not { Locked: false } view) throw new InvalidOperationException(Labels.ChooseClip);
                ChangeVideoEffect(() => document.InsertEffect(view, type.Id));
                if (selectedEffect is ulong prior && !view.Effects.Contains(prior) && !HasHandles(type.Id))
                    ClearEffectSelection();
                if (HasHandles(type.Id) && graph is { } updated &&
                    updated.Effects.Except(view.Effects).ToArray() is [var added]) SelectEffect(added);
            }
            var button = EffectItemButton(Labels.EffectName(type.Id, type.Name), Insert, Labels.AddEffect);
            button.Tag = type.Id;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            WireEffectDrag(button, Insert);
            if (attach) effectLibrary.Children.Add(button);
            return button;
        }
    }

    /// <summary>Change the highlighted entry without applying it.</summary>
    private void SelectEffectItem(Button button)
    {
        if (!ReferenceEquals(selectedEffectItem, button))
        {
            if (selectedEffectItem != null) ApplyMediaButtonStyle(selectedEffectItem, false);
            selectedEffectItem = button;
        }
        ApplyMediaButtonStyle(button, true);
    }

    /// <summary>Separate selection from activation on double click.</summary>
    private Button EffectItemButton(string label, Action apply, string? shortcut = null)
    {
        var button = new Button { Content = label };
        if (shortcut != null) ToolTip.SetTip(button, shortcut);
        button.Classes.Add("effect-item");
        ApplyMediaButtonStyle(button, false);
        button.Click += (_, _) =>
        {
            if (button.IsEffectivelyEnabled) SelectEffectItem(button);
        };
        IPointer? pendingPointer = null;
        Point pendingPosition = default;
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            pendingPointer = null;
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed ||
                !button.IsEffectivelyEnabled) return;
            if (e.ClickCount != 2) return;
            pendingPointer = e.Pointer;
            pendingPosition = e.GetPosition(button);
            SelectEffectItem(button);
        }, RoutingStrategies.Tunnel);
        button.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (pendingPointer != e.Pointer) return;
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed ||
                ((Vector)(e.GetPosition(button) - pendingPosition)).Length >= 5)
                pendingPointer = null;
        }, RoutingStrategies.Tunnel);
        button.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (pendingPointer != e.Pointer) return;
            pendingPointer = null;
            if (e.InitialPressMouseButton != MouseButton.Left || !button.IsEffectivelyEnabled) return;
            SelectEffectItem(button);
            Try(apply);
        }, RoutingStrategies.Tunnel);
        button.PointerCaptureLost += (_, _) => pendingPointer = null;
        button.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || !button.IsEffectivelyEnabled) return;
            e.Handled = true;
            SelectEffectItem(button);
            Try(apply);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        return button;
    }

    private ScrollViewer inspectorScroll = null!, graphScroll = null!;
    private sealed record EffectDrag(Workspace Owner, Action Apply, bool Caption);
    private static readonly DataFormat<EffectDrag> EffectFormat =
        DataFormat.CreateInProcessFormat<EffectDrag>("oak-effect");

    /// <summary>Associate a draggable effect with its application callback.</summary>
    private void WireEffectDrag(Button button, Action apply, bool caption = false) =>
        WireDrag(button, () => DataTransferItem.Create(EffectFormat, new EffectDrag(this, apply, caption)));

    /// <summary>Begin a transfer only after the pointer leaves the click threshold.</summary>
    private void WireDrag(Button button, Func<DataTransferItem> create, DragDropEffects effects = DragDropEffects.Copy)
    {
        (PointerPressedEventArgs Event, Point Position)? press = null;
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
                press = (e, e.GetPosition(button));
        }, RoutingStrategies.Tunnel);
        button.PointerCaptureLost += (_, _) => press = null;
        button.AddHandler(PointerReleasedEvent, (_, _) => press = null, RoutingStrategies.Tunnel);
        button.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (press is not { } start || start.Event.Pointer != e.Pointer ||
                !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed ||
                ((Vector)(e.GetPosition(button) - start.Position)).Length < 5) return;
            press = null;
            e.Handled = true;
            try
            {
                var data = new DataTransfer();
                var item = create();
                // AppKit requires a pasteboard item for each drag image. In-process
                // formats alone are invisible to it. Expose only a marker, not the payload.
                if (OperatingSystem.IsMacOS())
                    item.Set(DataFormat.CreateBytesApplicationFormat("org.oakvideoeditor.drag"), new byte[] { 1 });
                data.Add(item);
                await DragDrop.DoDragDropAsync(start.Event, data, effects);
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Route the transferred effect to its drop target.</summary>
    private bool HandleEffect(IDataTransfer data, bool captionsOnly, bool drop)
    {
        var effect = data.TryGetValue(EffectFormat);
        if (effect?.Owner != this || (captionsOnly && !effect.Caption)) return false;
        // A stale cue editor must not receive a drop aimed at a text clip.
        if (effect.Caption && !(captionsOnly ? CanApplyCueMotion : CanApplyTitleMotion)) return false;
        if (drop) Try(effect.Apply);
        return true;
    }

    /// <summary>Install drag and drop handling on an eligible control.</summary>
    private void AcceptEffects(Control panel, bool captionsOnly = false)
    {
        DragDrop.SetAllowDrop(panel, true);
        // Resolve the effect payload for this drag event.
        void Handle(DragEventArgs e, bool drop)
        {
            bool valid = (e.DragEffects & DragDropEffects.Copy) != 0 &&
                HandleEffect(e.DataTransfer, captionsOnly, drop);
            e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }
        DragDrop.AddDragOverHandler(panel, (_, e) => Handle(e, false));
        DragDrop.AddDropHandler(panel, (_, e) => Handle(e, true));
    }
}
