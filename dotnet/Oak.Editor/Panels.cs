using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Quercus;

// The media page temporarily borrows the contents of these dock tabs.
internal sealed class PanelSlot : Grid
{
    internal static Control? Resolve(Control? panel) =>
        panel is PanelSlot slot ? slot.Children.FirstOrDefault() : panel;
}

internal sealed partial class Panels : DockPanel
{
    private static readonly Oak.Views.PanelPalette Palette = new();
    private static readonly IBrush DarkSurface = (IBrush)Palette["DarkSurface"]!;
    private static readonly IBrush LightSurface = (IBrush)Palette["LightSurface"]!;
    private static readonly IBrush DarkCanvas = (IBrush)Palette["DarkCanvas"]!;
    private static readonly IBrush DarkHeader = (IBrush)Palette["DarkHeader"]!;
    private static readonly IBrush DarkGraphCanvas = (IBrush)Palette["DarkGraphCanvas"]!;
    private static readonly IBrush DarkControl = (IBrush)Palette["DarkControl"]!;
    private static readonly IBrush LightControlHover = (IBrush)Palette["LightControlHover"]!;
    private static readonly IBrush DarkControlHover = (IBrush)Palette["DarkControlHover"]!;
    private static readonly IBrush LightControlPressed = (IBrush)Palette["LightControlPressed"]!;
    private static readonly IBrush DarkControlPressed = (IBrush)Palette["DarkControlPressed"]!;
    private static readonly IBrush LightControlDisabled = (IBrush)Palette["LightControlDisabled"]!;
    private static readonly IBrush DarkControlDisabled = (IBrush)Palette["DarkControlDisabled"]!;
    private static readonly IBrush LightControlDisabledText = (IBrush)Palette["LightControlDisabledText"]!;
    private static readonly IBrush DarkControlDisabledText = (IBrush)Palette["DarkControlDisabledText"]!;
    private static readonly IBrush DarkSelection = (IBrush)Palette["DarkSelection"]!;
    private static readonly IBrush DarkRowSelection = (IBrush)Palette["DarkRowSelection"]!;
    private static readonly IBrush DarkIcon = (IBrush)Palette["DarkIcon"]!;
    private static readonly IBrush LightIcon = (IBrush)Palette["LightIcon"]!;
    private static readonly IBrush DarkTile = (IBrush)Palette["DarkTile"]!;
    private static readonly IBrush LightMuted = (IBrush)Palette["LightMuted"]!;
    private static readonly IBrush DarkPrimary = (IBrush)Palette["DarkPrimary"]!;
    private static readonly IBrush DarkPrimaryHover = (IBrush)Palette["DarkPrimaryHover"]!;
    private static readonly IBrush DarkPrimaryPressed = (IBrush)Palette["DarkPrimaryPressed"]!;
    private static readonly IBrush LightPrimaryHover = (IBrush)Palette["LightPrimaryHover"]!;
    private static readonly IBrush LightPrimaryPressed = (IBrush)Palette["LightPrimaryPressed"]!;
    private static readonly IBrush DarkNodeCard = (IBrush)Palette["DarkNodeCard"]!;
    private static readonly IBrush DarkNodeCardOff = (IBrush)Palette["DarkNodeCardOff"]!;
    private static readonly IBrush DarkNodeClip = (IBrush)Palette["DarkNodeClip"]!;
    private static readonly IBrush DarkNodeOff = (IBrush)Palette["DarkNodeOff"]!;
    private static readonly IBrush DarkNodeEffect = (IBrush)Palette["DarkNodeEffect"]!;
    private static readonly IBrush DarkNodeSelected = (IBrush)Palette["DarkNodeSelected"]!;
    private static readonly IBrush DarkNodeOutput = (IBrush)Palette["DarkNodeOutput"]!;
    private static readonly IBrush DarkNodeDisabled = (IBrush)Palette["DarkNodeDisabled"]!;
    private static readonly IBrush DarkNodeText = (IBrush)Palette["DarkNodeText"]!;
    private static readonly IBrush LightNodeText = (IBrush)Palette["LightNodeText"]!;
    private static readonly IBrush LightNodeClip = (IBrush)Palette["LightNodeClip"]!;
    private static readonly IBrush LightNodeOff = (IBrush)Palette["LightNodeOff"]!;
    private static readonly IBrush LightNodeEffect = (IBrush)Palette["LightNodeEffect"]!;
    private static readonly IBrush LightNodeSelected = (IBrush)Palette["LightNodeSelected"]!;
    private static readonly IBrush LightNodeOutput = (IBrush)Palette["LightNodeOutput"]!;
    private static readonly IBrush LightNodeDisabled = (IBrush)Palette["LightNodeDisabled"]!;
    private static readonly IBrush DarkNodeBorder = (IBrush)Palette["DarkNodeBorder"]!;
    private static readonly IBrush DarkAudioEnabled = (IBrush)Palette["DarkAudioEnabled"]!;
    private static readonly IBrush DarkAudioBypassed = (IBrush)Palette["DarkAudioBypassed"]!;
    private static readonly IBrush DarkAudioMuted = (IBrush)Palette["DarkAudioMuted"]!;
    private static readonly IBrush LightAudioEnabled = (IBrush)Palette["LightAudioEnabled"]!;
    private static readonly IBrush LightAudioBypassed = (IBrush)Palette["LightAudioBypassed"]!;
    private static readonly IBrush LightAudioMuted = (IBrush)Palette["LightAudioMuted"]!;
    private static readonly IBrush LightNodeBorder = (IBrush)Palette["LightNodeBorder"]!;

    internal static IBrush Surface => App.Defaults.Light ? LightSurface : DarkSurface;
    internal static readonly IBrush Accent = Brush.Parse("#73C6A3");
    internal static IBrush Canvas => App.Defaults.Light ? LightSurface : DarkCanvas;
    internal static IBrush Header => App.Defaults.Light ? LightSurface : DarkHeader;
    internal static IBrush GraphCanvas => App.Defaults.Light ? LightSurface : DarkGraphCanvas;
    internal static IBrush Text => App.Defaults.Light ? Brushes.Black : Brushes.White;
    internal static IBrush Muted => App.Defaults.Light ? LightMuted : Brushes.Silver;
    internal static IBrush Selection => App.Defaults.Light ? Accent : DarkSelection;
    internal static IBrush RowSelection => App.Defaults.Light ? Accent : DarkRowSelection;
    internal static IBrush SelectionText => App.Defaults.Light ? Brushes.Black : Brushes.White;
    internal static readonly IBrush OnAccent = Brushes.Black;
    internal static IBrush Icon => App.Defaults.Light ? LightIcon : DarkIcon;
    internal static IBrush Tile => App.Defaults.Light ? LightSurface : DarkTile;
    internal static IBrush Control => App.Defaults.Light ? LightSurface : DarkControl;
    internal static IBrush ControlText => App.Defaults.Light ? Brushes.Black : Brushes.White;
    internal static IBrush ControlHover => App.Defaults.Light ? LightControlHover : DarkControlHover;
    internal static IBrush ControlPressed => App.Defaults.Light ? LightControlPressed : DarkControlPressed;
    internal static IBrush ControlDisabled => App.Defaults.Light ? LightControlDisabled : DarkControlDisabled;
    internal static IBrush ControlDisabledText => App.Defaults.Light ? LightControlDisabledText : DarkControlDisabledText;
    internal static IBrush Primary => App.Defaults.Light ? Accent : DarkPrimary;
    internal static IBrush PrimaryHover => App.Defaults.Light ? LightPrimaryHover : DarkPrimaryHover;
    internal static IBrush PrimaryPressed => App.Defaults.Light ? LightPrimaryPressed : DarkPrimaryPressed;
    internal static IBrush PrimaryText => App.Defaults.Light ? Brushes.Black : Brushes.White;
    internal static IBrush NodeCard => App.Defaults.Light ? Brushes.White : DarkNodeCard;
    internal static IBrush NodeCardOff => App.Defaults.Light ? LightSurface : DarkNodeCardOff;
    internal static IBrush NodeBorder => App.Defaults.Light ? LightNodeBorder : DarkNodeBorder;
    internal static IBrush NodeClip => App.Defaults.Light ? LightNodeClip : DarkNodeClip;
    internal static IBrush NodeOff => App.Defaults.Light ? LightNodeOff : DarkNodeOff;
    internal static IBrush NodeEffect => App.Defaults.Light ? LightNodeEffect : DarkNodeEffect;
    internal static IBrush NodeSelected => App.Defaults.Light ? LightNodeSelected : DarkNodeSelected;
    internal static IBrush NodeOutput => App.Defaults.Light ? LightNodeOutput : DarkNodeOutput;
    internal static IBrush NodeDisabled => App.Defaults.Light ? LightNodeDisabled : DarkNodeDisabled;
    internal static IBrush NodeText => App.Defaults.Light ? LightNodeText : DarkNodeText;
    internal static IBrush AudioEnabled => App.Defaults.Light ? LightAudioEnabled : DarkAudioEnabled;
    internal static IBrush AudioBypassed => App.Defaults.Light ? LightAudioBypassed : DarkAudioBypassed;
    internal static IBrush AudioMuted => App.Defaults.Light ? LightAudioMuted : DarkAudioMuted;
    private readonly StackPanel strip = new() { Orientation = Orientation.Horizontal, Spacing = 1 };
    private readonly Grid host = new();
    private readonly ScrollViewer scroll;
    private sealed class Tab(Panels home, int id, string title, Button button, Button closeButton, Control content)
    {
        internal Panels Home = home;
        internal (Panels Group, int Slot)? PreviousDock;
        internal readonly int Id = id;
        internal readonly string Title = title;
        internal readonly Button Button = button;
        internal readonly Button CloseButton = closeButton;
        internal readonly Control Content = content;
        internal Panels Group = home;
        internal Window? Floating;
        internal bool Closed;
    }

    private readonly List<Tab> original = [], items = [];
    // Unlike items, order includes placeholders for all floating tabs. The
    // user may redock several windows in any order or drag their neighbours.
    private readonly List<Tab> order = [];
    private Tab? active;
    private Workspace owner = null!;
    private Panels[] targets = [];
    private OakEffects.EffectsView? effectsOwner;
    internal bool IsOpen(int index) => !original[index].Closed;
    internal bool HasTabs => items.Count > 0;
    internal void ShowFloating(bool visible)
    {
        foreach (var tab in original)
        {
            if (tab.Floating is not { } window || tab.Closed) continue;
            if (visible && !window.IsVisible) window.Show(owner);
            if (!visible && window.IsVisible) window.Hide();
        }
    }
    private Action notify = () => { };

    /// <summary>Create a dock group with a scrollable tab strip.</summary>
    public Panels(params (string Title, Control Panel)[] tabs)
    {
        Background = Surface;
        ClipToBounds = true;
        scroll = new ScrollViewer
        {
            Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, MinHeight = 28
        };
        scroll.AddHandler(PointerWheelChangedEvent, ScrollTabs, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SetDock(scroll, Dock.Top);
        Children.Add(scroll);
        Children.Add(host);
        foreach (var (title, panel) in tabs)
        {
            var close = NewCloseButton(title);
            var caption = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                Children = { new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }, close }
            };
            var button = new Button
            {
                Content = caption, Foreground = Brushes.White, CornerRadius = new(0),
                Padding = new Thickness(9, 4), FontSize = 12, BorderThickness = new(0)
            };
            AutomationProperties.SetName(button, title);
            ToolTip.SetTip(button, title + " · " + Labels.DockHint);
            var tab = new Tab(this, original.Count, title, button, close, panel);
            original.Add(tab);
            order.Add(tab);
            items.Add(tab);
            button.Click += (_, e) =>
            {
                if (e.Source == button) tab.Group.Activate(tab);
            };
            close.Click += (_, e) =>
            {
                e.Handled = true;
                Close(tab);
            };
            button.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Right or Key.Left)) return;
                var group = tab.Group;
                int n = group.items.Count;
                if (n == 0) return;
                var next = group.items[(group.items.IndexOf(tab) + (e.Key == Key.Right ? 1 : -1) + n) % n];
                group.Activate(next);
                next.Button.Focus();
                e.Handled = true;
            };
            strip.Children.Add(button);
            host.Children.Add(panel);
            WireTab(tab);
        }
        Select(0);
    }

    /// <summary>Build a close action scoped to one tab.</summary>
    private static Button NewCloseButton(string title)
    {
        string label = Labels.Translate("avalonia.ClosePanel", Labels.Chinese ? "关闭面板" : "Close panel") + " · " + title;
        var button = new Button
        {
            Content = "×", Width = 18, Height = 18, MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(0), BorderThickness = new(0), Background = Brushes.Transparent,
            CornerRadius = new(0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        return button;
    }

    /// <summary>Attach the group to its workspace.</summary>
    internal void Configure(Workspace window, Panels[] groups, Action changed, OakEffects.EffectsView? effects = null)
    {
        owner = window;
        targets = groups;
        notify = changed;
        effectsOwner = effects;
        if (effects != null) return;
        GotFocus += (_, _) => owner.activeGroup = this;
        AddHandler(PointerPressedEvent, (_, _) => owner.activeGroup = this,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    internal int SelectedIndex => original.FindIndex(tab => tab.Group.active == tab);
    // Focus commands must follow a tab after docking or floating it. Merely
    // selecting it would leave transport keys routed to the previous viewer.
    /// <summary>Move focus into the requested panel.</summary>
    internal void FocusPanel(int i)
    {
        Select(i);
        var tab = original[i];
        if (PanelSlot.Resolve(tab.Content) is not { } target) return;
        target.Focusable = true;
        target.Focus();
    }

    /// <summary>Activate a tab by position.</summary>
    internal void Select(int i)
    {
        var tab = original[i];
        if (tab.Closed)
        {
            if (tab.Floating != null) Float(tab);
            else RestoreClosed(tab);
        }
        if (tab.Floating is { } floating) floating.Activate();
        else
        {
            if (owner != null && tab.Group.effectsOwner == null)
            {
                if (owner.enlarged != null && owner.enlarged != tab.Group) owner.TogglePanel();
                owner.activeGroup = tab.Group;
            }
            tab.Group.Activate(tab);
        }
    }

    /// <summary>Find a panel in the dock order.</summary>
    private static int DockIndex(Panels group, Tab tab) =>
        group.order.TakeWhile(item => item != tab).Count(group.items.Contains);

    /// <summary>Return a closed tab to its group.</summary>
    private static void RestoreClosed(Tab tab)
    {
        var group = tab.Group;
        int at = DockIndex(group, tab);
        group.items.Insert(at, tab);
        group.strip.Children.Insert(at, tab.Button);
        if (!group.host.Children.Contains(tab.Content))
            group.host.Children.Insert(Math.Min(at, group.host.Children.Count), tab.Content);
        tab.Closed = false;
    }

    /// <summary>Present the selected tab and update its header.</summary>
    private void Activate(Tab? tab)
    {
        if (active != tab && PanelSlot.Resolve(active?.Content) is Viewer viewer) viewer.Pause();
        active = tab;
        foreach (var item in items) item.Content.IsVisible = item == tab;
        ApplyTheme();
        tab?.Button.BringIntoView();
        notify();
    }

    /// <summary>Refresh dock colors after a theme change.</summary>
    internal void ApplyTheme()
    {
        Background = Surface;
        foreach (var item in items)
        {
            item.Button.Background = item == active ? Accent : Surface;
            item.Button.Foreground = item != active && App.Defaults.Light ? Brushes.Black : Brushes.White;
            item.CloseButton.Foreground = item.Button.Foreground;
        }
        foreach (var tab in original)
            if (tab.Floating is { } window) window.Background = Surface;
    }

    /// <summary>Exclude close gestures from tab dragging.</summary>
    private static bool IsCloseButton(Tab tab, object? source) => source is Visual visual &&
        (visual == tab.CloseButton || visual.GetVisualAncestors().Contains(tab.CloseButton));

    /// <summary>Install selection and drag behavior on the header.</summary>
    private void WireTab(Tab tab)
    {
        var button = tab.Button;
        Point? start = null;
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (IsCloseButton(tab, e.Source) || !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                if (tab.Floating != null) tab.Floating.Close();
                else Float(tab);
                return;
            }
            start = e.GetPosition(owner);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        button.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var origin = start;
            start = null;
            if (IsCloseButton(tab, e.Source) || origin == null || e.InitialPressMouseButton != MouseButton.Left) return;
            var point = e.GetPosition(owner);
            if (((Vector)(point - origin.Value)).Length < 8) return;
            foreach (var target in tab.Group.targets)
            {
                Point local = e.GetPosition(target.scroll);
                if (!new Rect(target.scroll.Bounds.Size).Contains(local)) continue;
                int at = target.items.Count(t => t.Button.Bounds.Center.X < local.X + target.scroll.Offset.X);
                Move(tab, target, at);
                return;
            }
            Float(tab);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var detach = new MenuItem { Header = Labels.FloatPanel };
        detach.Click += (_, _) => Float(tab);
        var home = new MenuItem { Header = Labels.DockHome };
        home.Click += (_, _) => Move(tab, tab.Home, Math.Min(tab.Id,tab.Home.items.Count));
        button.ContextMenu = new ContextMenu { Items = { detach, home } };
    }

    /// <summary>Restore the default group arrangement.</summary>
    internal void ResetGroups()
    {
        if (owner.enlarged != null) owner.TogglePanel();
        var tabs = targets.SelectMany(group => group.order).OrderBy(tab => tab.Id).ToArray();
        foreach (var tab in tabs) tab.Floating?.Close();
        foreach (var tab in tabs) Move(tab, tab.Home, tab.Home.items.Count);
        foreach (var group in targets)
        {
            group.Select(0);
            group.scroll.Offset = default;
        }
        writeTracks?.Invoke(defaults);
    }

    // A shared tab has one header, content and floating window. Only its return
    // address changes while detached. Remember each workspace's dock position.
    internal void SwitchWorkspace(int id, Panels home)
    {
        var tab = original[id];
        if (home == tab.Home) return;
        var source = tab.Group;
        var (target, slot) = tab.PreviousDock ?? (home, home.order.Count);
        tab.PreviousDock = (source, source.order.IndexOf(tab));
        tab.Home = home;
        source.order.Remove(tab);
        target.order.Insert(Math.Clamp(slot, 0, target.order.Count), tab);
        tab.Group = target;
        if (tab.Floating != null) return;

        bool selected = source.active == tab;
        source.items.Remove(tab);
        source.strip.Children.Remove(tab.Button);
        source.host.Children.Remove(tab.Content);
        if (selected) source.Activate(source.items.FirstOrDefault());
        else source.notify();
        if (tab.Closed) return;
        RestoreClosed(tab);
        target.Activate(selected ? tab : target.active ?? tab);
    }

    /// <summary>Transfer a panel between dock groups.</summary>
    internal void MovePanel(int id, Panels target, int position) => Move(original[id], target, position);
    /// <summary>Detach a panel into its own window.</summary>
    internal Window FloatPanel(int id) => Float(original[id]);
    /// <summary>Find and close the requested panel.</summary>
    internal void ClosePanel(int id) => Close(original[id]);

    /// <summary>Pause hosted viewers before hiding their tab.</summary>
    private void Close(Tab tab)
    {
        if (tab.Closed) return;
        if (PanelSlot.Resolve(tab.Content) is Viewer viewer) viewer.Pause();
        tab.Closed = true;
        if (tab.Floating is { } floating)
        {
            floating.Hide();
            tab.Group.notify();
            return;
        }
        var source = tab.Group;
        int previous = source.items.IndexOf(tab);
        bool wasActive = source.active == tab;
        source.items.Remove(tab);
        source.strip.Children.Remove(tab.Button);
        tab.Content.IsVisible = false;
        Tab? next = source.active;
        if (wasActive)
        {
            source.active = null;
            next = source.items.Count == 0 ? null : source.items[Math.Clamp(previous, 0, source.items.Count - 1)];
        }
        if (source.items.Count == 0 && owner.enlarged == source) owner.TogglePanel();
        source.Activate(next);
    }

    /// <summary>Reparent a tab while preserving group order.</summary>
    private void Move(Tab tab, Panels target, int at)
    {
        if (tab.Floating is { } floating) floating.Close();
        var source = tab.Group;
        int previous = source.items.IndexOf(tab);
        if (source == target && previous >= 0 && previous < at) at--;
        if (!tab.Closed && source == target && previous == at) { target.Activate(tab); return; }
        source.order.Remove(tab);
        source.items.Remove(tab);
        source.strip.Children.Remove(tab.Button);
        source.host.Children.Remove(tab.Content);
        if (source.active == tab) source.active = null;
        tab.Group = target;
        tab.Closed = false;
        at = Math.Clamp(at, 0, target.items.Count);
        target.order.Insert(at == target.items.Count ? target.order.Count : target.order.IndexOf(target.items[at]), tab);
        target.items.Insert(at, tab);
        target.strip.Children.Insert(at, tab.Button);
        target.host.Children.Insert(at, tab.Content);
        if (source != target) source.Activate(source.active ?? source.items.FirstOrDefault());
        target.Activate(tab);
    }

    /// <summary>Transfer content ownership to a floating window.</summary>
    private Window Float(Tab tab)
    {
        if (owner.enlarged != null) owner.TogglePanel();
        if (tab.Floating is { } existing)
        {
            tab.Closed = false;
            tab.Content.IsVisible = true;
            if (!existing.IsVisible) existing.Show(owner);
            existing.Activate();
            tab.Group.notify();
            return existing;
        }
        var window = new Oak.Views.FloatingPanelView
        {
            DataContext = new Oak.Views.DialogHeading(tab.Title), Tag = this, Background = Surface
        };
        var source = tab.Group;
        source.items.Remove(tab);
        source.strip.Children.Remove(tab.Button);
        source.host.Children.Remove(tab.Content);
        if (source.active == tab) source.active = null;
        tab.Floating = window;
        tab.Closed = false;
        tab.Content.IsVisible = true;
        var close = NewCloseButton(tab.Title);
        close.Click += (_, e) =>
        {
            e.Handled = true;
            Close(tab);
        };
        DockPanel.SetDock(close, Dock.Right);
        window.Chrome.Children.Insert(0, close);
        var body = window.Body;
        body.Children.Add(tab.Content);
        var enabled = window.Bind(IsEnabledProperty, owner.PanelAvailability);
        if (tab.Content is Oak.Views.AssistantView)
        {
            // The shared window must not keep routing keys to its original workspace.
            window.KeyDown += (_, e) => owner.AssistantWindowKey(e);
        }
        else if (effectsOwner != null) effectsOwner.AttachFloating(window);
        else
        {
            owner.AttachShortcuts(window);
            window.KeyDown += owner.HandleShortcut;
        }
        // Reattach only if this window still owns the tab.
        void Restore()
        {
            if (tab.Floating != window) return;
            enabled.Dispose();
            body.Children.Remove(tab.Content);
            window.Content = null;
            tab.Floating = null;
            tab.Closed = false;
            RestoreClosed(tab);
            tab.Group.Activate(tab);
        }
        window.Closed += (_, _) => Restore();
        try { window.Show(owner); }
        catch { Restore(); throw; }
        source.Activate(source.active ?? source.items.FirstOrDefault());
        return window;
    }

    /// <summary>Scroll the strip without switching the active tab.</summary>
    private void ScrollTabs(object? sender, PointerWheelEventArgs e)
    {
        double limit = scroll.Extent.Width - scroll.Viewport.Width;
        if (limit <= 0) return;
        double delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - delta * 48, 0, limit), 0);
        e.Handled = true;
    }
}

internal sealed partial class Workspace
{
    private readonly StackPanel history = new() { Spacing = 2 };
    private Grid shellBody;
    internal IObservable<bool> PanelAvailability => shellBody.GetObservable(IsEnabledProperty);
    private Panels left = null!, center = null!;
    private readonly OutputMeter meter = new();
    private TimelineView timeline = null!;
    private const double SplitterSize = 6;
    private static readonly IBrush Separator = Brush.Parse("#545454");

    /// <summary>Construct a list panel for the workspace.</summary>
    private static ScrollViewer ListPanel(Control contents) => new()
    {
        Content = contents, Padding = new Thickness(10),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    internal Panels? activeGroup, enlarged;
    private Action? restoreLayout;

    /// <summary>Create a resize handle between adjacent docks.</summary>
    private static GridSplitter NewSplitter(GridResizeDirection direction)
    {
        var layout = new Oak.Views.DockLayout();
        var grid = direction == GridResizeDirection.Rows ? layout : (Grid)layout.Children[0];
        var splitter = grid.Children.OfType<GridSplitter>().First();
        grid.Children.Remove(splitter);
        BindSplitter(splitter);
        return splitter;
    }

    private static void BindSplitter(GridSplitter splitter)
    {
        splitter.Background = Separator;
        splitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
        splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
        splitter.VerticalAlignment = VerticalAlignment.Stretch;
        splitter.PointerEntered += (_, _) => splitter.Background = Panels.Accent;
        splitter.PointerExited += (_, _) => splitter.Background = Separator;

    }

    // Keep the visual parent stable. Reparenting a Wayland viewer can tear
    // down its native surface in the middle of playback.
    /// <summary>Toggle the enlarged panel layout.</summary>
    internal void TogglePanel()
    {
        if (restoreLayout is { } restore)
        {
            restoreLayout = null;
            enlarged = null;
            restore();
            return;
        }
        var group = activeGroup ?? lower;
        var top = (Grid)shellBody.Children[0];
        // Splitters occupy their own tracks between the three dock columns.
        int column = group == left ? 0 : group == center ? 2 : group == right ? 4 : -1;
        var rows = shellBody.RowDefinitions;
        var columns = top.ColumnDefinitions;
        var heights = rows.Select(row => row.Height).ToArray();
        var widths = columns.Select(col => col.Width).ToArray();
        var minimums = columns.Select(c => c.MinWidth).ToArray();
        var minimumHeights = rows.Select(r => r.MinHeight).ToArray();
        var topVisibility = top.Children.Select(child => child.IsVisible).ToArray();
        var shellVisibility = shellBody.Children.Select(child => child.IsVisible).ToArray();
        double gap = shellBody.RowSpacing, spacing = top.ColumnSpacing;
        restoreLayout = () =>
        {
            for (int i = 0; i < rows.Count; i++) rows[i].Height = heights[i];
            for (int i = 0; i < columns.Count; i++) columns[i].Width = widths[i];
            for (int i = 0; i < columns.Count; i++) columns[i].MinWidth = minimums[i];
            for (int i = 0; i < rows.Count; i++) rows[i].MinHeight = minimumHeights[i];
            shellBody.RowSpacing = gap;
            top.ColumnSpacing = spacing;
            top.IsVisible = lower.IsVisible = true;
            for (int i = 0; i < top.Children.Count && i < topVisibility.Length; i++)
                top.Children[i].IsVisible = topVisibility[i];
            for (int i = 0; i < shellBody.Children.Count && i < shellVisibility.Length; i++)
                shellBody.Children[i].IsVisible = shellVisibility[i];
        };
        enlarged = group;
        foreach (var c in columns) c.MinWidth = 0;
        foreach (var r in rows) r.MinHeight = 0;
        shellBody.RowSpacing = top.ColumnSpacing = 0;
        rows[1].Height = new GridLength(0);
        if (group == lower)
        {
            rows[0].Height = new GridLength(0);
            lower.IsVisible = true;
            top.IsVisible = false;
            foreach (var child in shellBody.Children) child.IsVisible = child == lower;
            foreach (var child in top.Children)
                if (child is GridSplitter) child.IsVisible = false;
        }
        else
        {
            rows[2].Height = new GridLength(0);
            lower.IsVisible = false;
            top.IsVisible = true;
            foreach (var child in shellBody.Children) child.IsVisible = child == top;
            for (int i = 0; i < columns.Count; i++) if (i != column) columns[i].Width = new GridLength(0);
            foreach (var child in top.Children) child.IsVisible = Grid.GetColumn(child) == column;
        }
    }

    /// <summary>Arrange dock groups and their splitters.</summary>
    private void BuildLayout()
    {
        resolutionPreset.SelectionChanged += (_, _) =>
        {
            if (updatingSequenceFields || resolutionPreset.SelectedItem is not PropertyDetails.ResolutionPreset preset ||
                preset.Width == 0) return;
            updatingSequenceFields = true;
            try
            {
                width.Text = preset.Width.ToString();
                height.Text = preset.Height.ToString();
            }
            finally { updatingSequenceFields = false; }
        };
        frameRatePreset.SelectionChanged += (_, _) =>
        {
            if (updatingSequenceFields || frameRatePreset.SelectedItem is not PropertyDetails.FrameRatePreset preset ||
                preset.Rate.Denominator == 0) return;
            updatingSequenceFields = true;
            try
            {
                numerator.Text = preset.Rate.Numerator.ToString();
                denominator.Text = preset.Rate.Denominator.ToString();
            }
            finally { updatingSequenceFields = false; }
        };
        width.TextChanging += (_, _) => MatchResolutionPreset();
        height.TextChanging += (_, _) => MatchResolutionPreset();
        numerator.TextChanging += (_, _) => MatchFrameRatePreset();
        denominator.TextChanging += (_, _) => MatchFrameRatePreset();
        var properties = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                sequenceInformation,
                Field(Labels.Translate("ui.NewProjectDialog.resolution_preset", "Resolution preset"), resolutionPreset),
                Field(Labels.Translate("ui.NewProjectDialog.frame_rate_preset", "Frame rate preset"), frameRatePreset),
                Field(Labels.Name, title), Row(Field(Labels.Width, width), Field(Labels.Height, height)),
                Row(Field(Labels.Numerator, numerator), Field(Labels.Denominator, denominator)), interlaced,
                Row(ActionButton(Labels.Create, Create), apply),
                ActionButton(Labels.Discard, () => ResetSequenceFields(selected ?? DefaultFormat))
            }
        };
        var historyPanel = new StackPanel { Spacing = 8, Children = { Row(undo, redo), history } };
        var cameraPanel = BuildCameras();
        sourceHome.Children.Add(sourceViewer);
        binHome.Children.Add(BuildBrowser());
        left = new Panels((Labels.Source, sourceHome), (Labels.Project, binHome), (Labels.Cameras, cameraPanel), (Labels.Effects, EffectLibrary()));
        transport.LevelsChanged += meter.Set;
        InitializeGraphGestures();
        graphScroll = ListPanel(graphTransform);
        graphTransform.Child = nodeCanvas;
        center = new Panels((Labels.Timeline, sequenceViewer), (Labels.Nodes, GraphPanel()));
        var monitors = new DockPanel();
        DockPanel.SetDock(meter, Dock.Right);
        monitors.Children.Add(meter);
        monitors.Children.Add(center);
        inspectorScroll = ListPanel(effectStack);
        var captions = BuildCaptions();
        AcceptEffects(captions, captionsOnly: true);
        right = new Panels((Labels.Inspector, inspectorScroll), (Labels.History, ListPanel(historyPanel)),
            (Labels.Captions, captions), (Labels.Ai, BuildAssistant()), (Labels.Properties, ListPanel(properties)));
        // Colour the existing gaps so even two edge-to-edge black frames
        // have distinct panel boundaries, without shrinking either viewport.
        var layout = new Oak.Views.DockLayout();
        var top = (Grid)layout.Children[0];
        foreach (var splitter in top.Children.OfType<GridSplitter>()) BindSplitter(splitter);
        BindSplitter((GridSplitter)layout.Children[1]);
        Grid.SetColumn(left, 0);
        Grid.SetColumn(monitors, 2);
        Grid.SetColumn(right, 4);
        top.Children.Add(left);

        top.Children.Add(monitors);

        top.Children.Add(right);
        addTitle = ActionButton(Labels.AddTextClip, () => TextDialog(null, ""));
        addVideo = ActionButton(Labels.NewVideo, () => AddTrack(TrackMedia.Video));
        addAudio = ActionButton(Labels.NewAudio, () => AddTrack(TrackMedia.Audio));
        split = ActionButton(Labels.Split, SplitTargets, "Ctrl+K");
        timeline = new(document, frame => sequenceViewer.Seek(frame), addVideo, addAudio, addCaptionTrack, split, addTitle);
        AcceptMedia();
        ConfigureTimelineMenus();
        BindTransport(timeline, sequenceViewer);
        BindTransport(sequenceViewer, sequenceViewer);
        BindTransport(sourceViewer, sourceViewer);
        timeline.ActivateClip += OpenClip;
        timeline.AddAt = (track, at) => Try(() => TextDialog(null, "", target: track, at: at));
        timeline.RecordAt = (track, at) => Try(() => RecordDialog(track, at));
        timeline.OpenCue += id => Try(() => OpenCaption(id));
        timeline.EditCues += EditCues;
        timeline.CueMenu = CueMenu;
        timeline.CaptionTarget = index =>
        {
            if (originalCue == null && index >= 0 && index < captionTrack.ItemCount) captionTrack.SelectedIndex = index;
        };
        timeline.Inspect += id => Try(() => Inspect(id));
        timeline.Razor = (targets, at) => Try(() => Change(() => document.Split(ActiveSequence.Id, targets, at)));
        timeline.Transition = (id, head) => Try(() =>
        {
            if (document.Tracks(ActiveSequence.Id).Any(t => t.Media == TrackMedia.Video && t.Blocks.Any(b => b.Id == id)))
                AddTimelineTransition(id, head, TransitionStyle.CrossDissolve);
            else Change(() => document.ClipCommand(ActiveSequence.Id, [id], EditOperation.AddDefaultTransition, "", 1, preferences.TransitionSeconds));
        });
        timeline.RemoveTransition = id => Try(() => RemoveTimelineTransition(id));
        timeline.TransitionMenu = id => new ContextMenu { Items = {
            Item(Labels.Inspector, () => timeline.SelectTransition(id)),
            Item(RemoveTransitionLabel, () => RemoveTimelineTransition(id), "Delete") } };
        timeline.CommitPrecision += (id, tool, head, delta) =>
            Try(() => Change(() => document.PrecisionEdit(ActiveSequence.Id, id, tool, head, delta)));
        timeline.CommitTrim += (plan, frame) => Try(() => Change(() => document.Trim(plan, frame)));
        timeline.DeleteClips += (seq, ids, cues, ripple) => Try(() => Change(() => document.DeleteSelection(seq, ids, cues, ripple)));
        timeline.MoveWithCaptions += (plan, delta, transfer, before, ids, offset) =>
            Try(() => Change(() => document.Move(plan, delta, transfer, (before, before.MoveCues(ids.ToHashSet(), delta, offset)))));
        timeline.CommitMove += (plan, delta, transfer) => Try(() => Change(() => document.Move(plan, delta, transfer)));
        timeline.MoveError += message => status.Text = message;
        timeline.SwitchTrack += (track, control, value) =>
            Try(() => Change(() => document.SetTrack(track, control, value),
                scope: control != TrackSwitch.Locked && timeline.IsAudioTrack(track)
                    ? RefreshScope.AudioSwitch : RefreshScope.Project));
        sequenceViewer.PositionChanged += _ => editBoundary = null;
        sequenceViewer.PositionChanged += timeline.MoveTo;
        sequenceViewer.PositionChanged += frame =>
        {
            if (selected is { } seq)
                EditorSession.PublishOpenFxTime(frame * (double)seq.FrameRate.Denominator /
                    seq.FrameRate.Numerator, pluginDuration);
        };
        sequenceViewer.PositionChanged += _ => ScheduleCameras();
        AcceptEffects(inspectorScroll);
        AcceptEffects(graphScroll);
        lower = new Panels((Labels.Tracks, timeline));
        Panels[] groups = [left, center, right, lower];
        foreach (var group in groups) group.Configure(this, groups, () =>
        {
            RefreshPosters();
            if (camerasVisible == cameraPanel.IsEffectivelyVisible) return;
            camerasVisible = cameraPanel.IsEffectivelyVisible;
            ResetCameras();
            if (camerasVisible) ScheduleCameras();
        });
        Grid.SetRow(lower, 2);
        shellBody.Children.Clear();
        layout.IsEnabled = shellBody.IsEnabled;
        layout.Background = shellBody.Background;
        var container = (Grid)shellBody.Parent!;
        container.Children.Remove(shellBody);
        container.Children.Insert(0, layout);
        shellBody = layout;
        left.TrackSizes((Grid)layout.Children[0],layout,0);
        foreach (var page in new Control[] { compositor, MediaWorkspace, Delivery, pageStrip })
            page.Bind(IsEnabledProperty, shellBody.GetObservable(IsEnabledProperty));
        shellBody.Children.Add(lower);
    }

    /// <summary>Rebuild the history list around the current revision.</summary>
    private void UpdateHistory()
    {
        history.Children.Clear();
        long current = EditHistory.Position;
        long count = EditHistory.Count;
        history.Children.Add(new TextBlock { Text = $"{current} / {count}" });
        // Keep native command lookups bounded on long projects.
        long first = Math.Max(0, Math.Min(current - 50, count - 100));
        for (long i = first; i < Math.Min(first + 100, count); i++)
            history.Children.Add(new TextBlock
            {
                Text = $"{i + 1}    {EditHistory.Name(i)}", Padding = new Thickness(5),
                Background = i + 1 == current ? Panels.Accent : Brushes.Transparent,
                Opacity = i < current ? 1 : .55
            });
    }
}
