using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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
                if (Equals(command.Header, Labels.ActionSearch)) continue;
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
        var list = new StackPanel { Spacing = 2 };
        var dialog = new Oak.Views.CommandPaletteView { DataContext = new Oak.Views.DialogHeading(Labels.ActionSearch) };
        DockPanel.SetDock(search, Dock.Top);
        dialog.LayoutRoot.Children.Insert(0, search);
        dialog.Scroller.Content = list;
        // Update matches after the query changes.
        void Filter()
        {
            list.Children.Clear();
            foreach (var (name, command) in SearchCommands())
            {
                if (only != null && !only.Items.Contains(command)) continue;
                if (!name.Contains(search.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)) continue;
                var run = ActionButton(name, () =>
                {
                    dialog.Close();
                    if (command.IsEnabled)
                        command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                });
                run.HorizontalAlignment = HorizontalAlignment.Stretch;
                run.IsEnabled = command.IsEnabled;
                list.Children.Add(run);
            }
        }
        Filter();
        search.TextChanged += (_, _) => Filter();
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        dialog.Opened += (_, _) => search.Focus();
        _ = dialog.ShowDialog(this);
    }
}
