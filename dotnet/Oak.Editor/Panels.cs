using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class Panels : DockPanel
{
    private static readonly IBrush DarkSurface = Brush.Parse("#242424"), LightSurface = Brush.Parse("#ECECEC");
    private static readonly IBrush DarkCanvas = Brush.Parse("#222222"), DarkHeader = Brush.Parse("#2E2E2E");
    private static readonly IBrush DarkGraphCanvas = Brush.Parse("#191B1E");
    private static readonly IBrush DarkControl = Brush.Parse("#333333"), LightControlHover = Brush.Parse("#DCDCDC");
    private static readonly IBrush DarkControlHover = Brush.Parse("#3F3F3F"), LightControlPressed = Brush.Parse("#D0D0D0");
    private static readonly IBrush DarkControlPressed = Brush.Parse("#4A4A4A"), LightControlDisabled = Brush.Parse("#E4E4E4");
    private static readonly IBrush DarkControlDisabled = Brush.Parse("#2E2E2E"), LightControlDisabledText = Brush.Parse("#555555");
    private static readonly IBrush DarkControlDisabledText = Brush.Parse("#A0A0A0");
    private static readonly IBrush DarkSelection = Brush.Parse("#365376"), DarkRowSelection = Brush.Parse("#304458");
    private static readonly IBrush DarkIcon = Brush.Parse("#85BDFF"), LightIcon = Brush.Parse("#175CA3");
    private static readonly IBrush DarkTile = Brush.Parse("#151617"), LightMuted = Brush.Parse("#4A4A4A");
    private static readonly IBrush DarkPrimary = Brush.Parse("#3570AD"), DarkPrimaryHover = Brush.Parse("#3D7DBE");
    private static readonly IBrush DarkPrimaryPressed = Brush.Parse("#2D6095"), LightPrimaryHover = Brush.Parse("#3D84CF");
    private static readonly IBrush LightPrimaryPressed = Brush.Parse("#2F75BD");
    private static readonly IBrush DarkNodeCard = Brush.Parse("#30343A"), DarkNodeCardOff = Brush.Parse("#292C31");
    private static readonly IBrush DarkNodeClip = Brush.Parse("#305673"), DarkNodeOff = Brush.Parse("#514853");
    private static readonly IBrush DarkNodeEffect = Brush.Parse("#34564D"), DarkNodeSelected = Brush.Parse("#3B536B");
    private static readonly IBrush DarkNodeOutput = Brush.Parse("#414850"), DarkNodeDisabled = Brush.Parse("#45464A");
    private static readonly IBrush DarkNodeText = Brush.Parse("#D5D9DF"), LightNodeText = Brush.Parse("#222222");
    private static readonly IBrush LightNodeClip = Brush.Parse("#D6E7F8"), LightNodeOff = Brush.Parse("#EADFEB");
    private static readonly IBrush LightNodeEffect = Brush.Parse("#D4ECE1"), LightNodeSelected = Brush.Parse("#C7DDF5");
    private static readonly IBrush LightNodeOutput = Brush.Parse("#E2E5E9"), LightNodeDisabled = Brush.Parse("#E6E6E6");
    private static readonly IBrush DarkNodeBorder = Brush.Parse("#52645F"), DarkAudioEnabled = Brush.Parse("#83C5AE");
    private static readonly IBrush DarkAudioBypassed = Brush.Parse("#B0A6A6"), DarkAudioMuted = Brush.Parse("#AAAEB5");
    private static readonly IBrush LightAudioEnabled = Brush.Parse("#1C6B50"), LightAudioBypassed = Brush.Parse("#6B5A5A");
    private static readonly IBrush LightAudioMuted = Brush.Parse("#555A61"), LightNodeBorder = Brush.Parse("#9FB3AD");
    internal static IBrush Surface => App.Defaults.Light ? LightSurface : DarkSurface;
    internal static readonly IBrush Accent = Brush.Parse("#4A90D9");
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
        internal readonly Panels Home = home;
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
    private Action notify = () => { };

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

    internal void Configure(Workspace window, Panels[] groups, Action changed)
    {
        owner = window;
        targets = groups;
        notify = changed;
        GotFocus += (_, _) => owner.activeGroup = this;
        AddHandler(PointerPressedEvent, (_, _) => owner.activeGroup = this,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    internal int SelectedIndex => original.FindIndex(tab => tab.Group.active == tab);
    // Focus commands must follow a tab after docking or floating it. Merely
    // selecting it would leave transport keys routed to the previous viewer.
    internal void FocusPanel(int i)
    {
        Select(i);
        var tab = original[i];
        tab.Content.Focusable = true;
        tab.Content.Focus();
    }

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
            if (owner != null)
            {
                if (owner.enlarged != null && owner.enlarged != tab.Group) owner.TogglePanel();
                owner.activeGroup = tab.Group;
            }
            tab.Group.Activate(tab);
        }
    }

    private static int DockIndex(Panels group, Tab tab) =>
        group.order.TakeWhile(item => item != tab).Count(group.items.Contains);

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

    private void Activate(Tab? tab)
    {
        if (active != tab && active?.Content is Viewer viewer) viewer.Pause();
        active = tab;
        foreach (var item in items) item.Content.IsVisible = item == tab;
        ApplyTheme();
        tab?.Button.BringIntoView();
        notify();
    }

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

    private static bool IsCloseButton(Tab tab, object? source) => source is Visual visual &&
        (visual == tab.CloseButton || visual.GetVisualAncestors().Contains(tab.CloseButton));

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
            foreach (var target in targets)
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
        home.Click += (_, _) => Move(tab, tab.Home, tab.Id);
        button.ContextMenu = new ContextMenu { Items = { detach, home } };
    }

    internal void ResetGroups()
    {
        if (owner.enlarged != null) owner.TogglePanel();
        foreach (var group in targets)
            foreach (var tab in group.original)
                tab.Floating?.Close();
        foreach (var group in targets)
            foreach (var tab in group.original)
                Move(tab, group, group.items.Count);
        foreach (var group in targets)
        {
            group.Select(0);
            group.scroll.Offset = default;
        }
    }

    internal void MovePanel(int id, Panels target, int position) => Move(original[id], target, position);
    internal Window FloatPanel(int id) => Float(original[id]);
    internal void ClosePanel(int id) => Close(original[id]);

    private void Close(Tab tab)
    {
        if (tab.Closed) return;
        if (tab.Content is Viewer viewer) viewer.Pause();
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
        var window = new Window
        {
            Tag = this, Title = tab.Title, Width = 780, Height = 490, MinWidth = 240, MinHeight = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Surface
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
        var chrome = new DockPanel { MinHeight = 28 };
        chrome.Children.Add(close);
        chrome.Children.Add(new TextBlock
        {
            Text = tab.Title, Margin = new Thickness(9, 4), VerticalAlignment = VerticalAlignment.Center
        });
        DockPanel.SetDock(chrome, Dock.Top);
        var body = new DockPanel();
        body.Children.Add(chrome);
        body.Children.Add(tab.Content);
        window.Content = body;
        var enabled = window.Bind(IsEnabledProperty, owner.PanelAvailability);
        owner.AttachShortcuts(window);
        window.KeyDown += owner.HandleShortcut;
        void Restore()
        {
            if (tab.Floating != window) return;
            enabled.Dispose();
            body.Children.Remove(tab.Content);
            window.Content = null;
            tab.Floating = null;
            tab.Closed = false;
            int at = DockIndex(source, tab);
            source.items.Insert(at, tab);
            source.strip.Children.Insert(at, tab.Button);
            source.host.Children.Insert(at, tab.Content);
            source.Activate(tab);
        }
        window.Closed += (_, _) => Restore();
        try { window.Show(owner); }
        catch { Restore(); throw; }
        source.Activate(source.active ?? source.items.FirstOrDefault());
        return window;
    }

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
    private readonly Grid shellBody = new();
    internal IObservable<bool> PanelAvailability => shellBody.GetObservable(IsEnabledProperty);
    private Panels left = null!, center = null!;
    private readonly OutputMeter meter = new();
    private TimelineView timeline = null!;
    private const double SplitterSize = 6;
    private static readonly IBrush Separator = Brush.Parse("#545454");

    private static ScrollViewer ListPanel(Control contents) => new()
    {
        Content = contents, Padding = new Thickness(10),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    internal Panels? activeGroup, enlarged;
    private Action? restoreLayout;

    private static GridSplitter NewSplitter(GridResizeDirection direction)
    {
        bool columns = direction == GridResizeDirection.Columns;
        var splitter = new GridSplitter
        {
            Background = Separator,
            ResizeDirection = direction,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Cursor = new Cursor(columns ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Width = columns ? SplitterSize : double.NaN,
            Height = columns ? double.NaN : SplitterSize
        };
        splitter.PointerEntered += (_, _) => splitter.Background = Panels.Accent;
        splitter.PointerExited += (_, _) => splitter.Background = Separator;
        return splitter;
    }

    // Keep the visual parent stable. Reparenting a Wayland viewer can tear
    // down its native surface in the middle of playback.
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
        left = new Panels((Labels.Source, sourceViewer), (Labels.Project, BuildBrowser()), (Labels.Cameras, cameraPanel), (Labels.Effects, EffectLibrary()));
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
        var top = new Grid
        {
            ColumnDefinitions = new("22*,6,51*,6,27*"), ColumnSpacing = 0,
            Background = Separator
        };
        top.ColumnDefinitions[0].MinWidth = 140;
        top.ColumnDefinitions[2].MinWidth = 220;
        top.ColumnDefinitions[4].MinWidth = 150;
        var leftSplitter = NewSplitter(GridResizeDirection.Columns);
        var rightSplitter = NewSplitter(GridResizeDirection.Columns);
        Grid.SetColumn(leftSplitter, 1);
        Grid.SetColumn(rightSplitter, 3);
        Grid.SetColumn(left, 0);
        Grid.SetColumn(monitors, 2);
        Grid.SetColumn(right, 4);
        top.Children.Add(left);
        top.Children.Add(leftSplitter);
        top.Children.Add(monitors);
        top.Children.Add(rightSplitter);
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
        timeline.EditTitle += OpenTitle;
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
        shellBody.RowDefinitions = new("53*,6,47*");
        shellBody.RowDefinitions[0].MinHeight = 160;
        shellBody.RowDefinitions[2].MinHeight = 120;
        shellBody.RowSpacing = 0;
        var splitter = NewSplitter(GridResizeDirection.Rows);
        Grid.SetRow(splitter, 1);
        shellBody.Children.Add(top);
        shellBody.Children.Add(splitter);
        shellBody.Children.Add(lower);
    }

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
