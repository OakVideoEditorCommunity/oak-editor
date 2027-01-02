using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

internal static class PanelSearch
{
    // Keep search shortcuts local to the owning dock, including floating windows.
    internal static void Attach(Control scope, TextBox search, Func<Control?>? first = null)
    {
        scope.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!search.IsEffectivelyVisible || !search.IsEffectivelyEnabled) return;
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                search.Focus();
                search.SelectAll();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        search.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(search.Text))
            {
                search.Clear();
                e.Handled = true;
            }
            else if (e.Key is Key.Down or Key.Enter && first?.Invoke() is { } row)
            {
                row.Focus();
                row.BringIntoView();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }
}
