using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;

internal sealed partial class Workspace
{
    private readonly LayoutTransformControl graphTransform = new();
    private double graphScale = 1;
    private WindowState beforeFullScreen;

    /// <summary>Toggle the workspace window between fullscreen and normal display.</summary>
    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = beforeFullScreen;
        else
        {
            beforeFullScreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    /// <summary>Assemble the graph controls and editing surface.</summary>
    private Control GraphPanel()
    {
        var tools = Row(ActionButton("−", () => ZoomGraph(.8), Labels.GraphOut),
            ActionButton("+", () => ZoomGraph(1.25), Labels.GraphIn),
            ActionButton(Labels.FitGraph, () => ZoomGraph(0)));
        DockPanel.SetDock(tools, Dock.Top);
        return new DockPanel { Children = { tools, graphScroll } };
    }

    /// <summary>Adjust the graph scale around its current view.</summary>
    private void ZoomGraph(double factor)
    {
        center.Select(1);
        UpdateLayout();
        graphScale = factor > 0 ? Math.Clamp(factor * graphScale, .1, 3) :
            Math.Min(1, Math.Min(Math.Max(1, graphScroll.Bounds.Width - 24) / nodeCanvas.Width,
                Math.Max(1, graphScroll.Bounds.Height - 24) / nodeCanvas.Height));
        graphTransform.LayoutTransform = new ScaleTransform(graphScale, graphScale);
        if (factor == 0) graphScroll.Offset = default;
    }

    /// <summary>Find commands in the active menu hierarchy.</summary>
    private IEnumerable<(string Name, MenuItem Command)> SearchCommands()
    {
        // Traverse nested menu items and collect matching commands.
        IEnumerable<(string Name, MenuItem Command)> Walk(MenuItem group, string prefix)
        {
            foreach (var command in group.Items.OfType<MenuItem>())
            {
                if (!command.IsVisible || !command.IsEnabled || Equals(command.Header, Labels.ActionSearch)) continue;
                string name = $"{prefix}  ›  {command.Header}";
                if (command == exportSubtitleMenu || command == recentMenu)
                {
                    foreach (var track in command.Items.OfType<MenuItem>())
                        yield return ($"{name}  ›  {track.Header}", track);
                }
                else if (command.Items.OfType<MenuItem>().Any())
                {
                    foreach (var child in Walk(command, name)) yield return child;
                }
                else yield return (name, command);
            }
        }
        foreach (var group in menu.Items.OfType<MenuItem>())
        foreach (var item in Walk(group, $"{group.Header}")) yield return item;
    }

    /// <summary>Open command search from the workspace.</summary>
    private void ShowCommands() => ShowCommands(null);

    /// <summary>Present command search with the supplied initial state.</summary>
    private void ShowCommands(MenuItem? only)
    {
        var search = new TextBox { PlaceholderText = Labels.ActionSearch };
        var list = new ListBox();
        var commands = SearchCommands().Where(c => only == null || only.Items.Contains(c.Command)).ToList();
        if (only == null)
            foreach (var page in pageStrip.Children.OfType<Avalonia.Controls.Primitives.ToggleButton>())
                if (page.Tag is string id && page.IsVisible)
                {
                    string label = ToolTip.GetTip(page)?.ToString() ?? id;
                    commands.Add((Local("工作区", "Workspace") + " › " + label, Item(label, () => SelectPage(id))));
                }
        if (only == null && menuPage == "edit")
        {
            var focused = FocusManager?.GetFocusedElement() as Control;
            var target = focused is null or TextBox ? this : focused;
            foreach (var entry in Shortcuts.Registry)
            {
                if (entry.Id == "actionsearch" || !CommandHasFocus(entry.Id) ||
                    commandItems.ContainsKey(entry.Id) || entry.Keys.Length == 0) continue;
                if (Shortcuts.Parse(entry.Keys[0]) is not { } gesture) continue;
                var binding = DisplayGesture(gesture);
                if (binding != null && commands.Any(c => binding.Equals(c.Command.InputGesture))) continue;
                var item = Item(entry.ToString(), () =>
                {
                    if (!target.IsEffectivelyEnabled || !target.IsEffectivelyVisible) return;
                    redirected = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers };
                    try { target.RaiseEvent(redirected); }
                    finally { redirected = null; }
                });
                item.InputGesture = binding;
                commands.Add(($"{Labels.EditMenu}  ›  {entry}", item));
            }
        }
        if (only == null && menuPage == "effects" && effectsView is { } fx)
        {
            foreach (var context in new[] { fx.LayerList.ContextMenu, fx.Tracks.ContextMenu })
                if (context != null)
                    foreach (var item in context.Items.OfType<MenuItem>())
                        if (item.Tag is string id && item.Items.Count == 0 && item.IsEnabled && item.IsVisible &&
                            !commands.Any(c => Equals(c.Command.Tag, id)))
                            commands.Add(($"{Labels.Effects}  ›  {item.Header}", item));
        }
        var matches = new List<MenuItem>();
        var dialog = new Oak.Views.CommandPaletteView { DataContext = new Oak.Views.DialogHeading(Labels.ActionSearch) };
        DockPanel.SetDock(search, Dock.Top);
        dialog.LayoutRoot.Children.Insert(0, search);
        dialog.Scroller.Content = list;
        // Update matches after the query changes.
        void Filter()
        {
            matches.Clear();
            var names = new List<string>();
            var terms = (search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var (name, command) in commands)
            {
                var title = command.InputGesture is { } key ? $"{name}    {key}" : name;
                if (!command.IsEnabled || !terms.All(t => title.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
                matches.Add(command);
                names.Add(title);
            }
            list.ItemsSource = names;
            list.SelectedIndex = names.Count == 0 ? -1 : 0;
        }
        void Run()
        {
            if (list.SelectedIndex < 0) return;
            var command = matches[list.SelectedIndex];
            dialog.Close();
            if (command.IsEnabled)
                command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        }
        Filter();
        search.TextChanged += (_, _) => Filter();
        list.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Control c &&
                (c is ListBoxItem || c.FindAncestorOfType<ListBoxItem>() != null)) Run();
        };
        dialog.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.Close();
            else if (e.Key == Key.Enter) Run();
            else if (e.Key is Key.Up or Key.Down && matches.Count > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, matches.Count - 1);
                list.ScrollIntoView(list.SelectedIndex);
            }
            else return;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        dialog.Opened += (_, _) => search.Focus();
        _ = dialog.ShowDialog(this);
    }
}
