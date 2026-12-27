using Avalonia.Controls;
using Oak.Application;

internal sealed partial class Panels
{
    private int[] Counts => targets.Select(group => group.original.Count).ToArray();

    /// <summary>Serialize panel membership and layout for the next workspace.</summary>
    internal void SaveGroups(string file)
    {
        // Capture one group without retaining its controls.
        DockTab[] Snapshot(Panels group)
        {
            return group.order.Select(tab =>
            {
                int home = Array.IndexOf(targets, tab.Home);
                if (tab.Floating is not { } window) return new DockTab(home, tab.Id, tab == group.active, Closed: tab.Closed);
                return new DockTab(home, tab.Id, false,
                    Math.Clamp((int)window.ClientSize.Width, 240, 16384),
                    Math.Clamp((int)window.ClientSize.Height, 160, 16384), tab.Closed);
            }).ToArray();
        }
        new DockLayout(1, targets.Select(Snapshot).ToArray()).Save(file, Counts);
    }

    // Reparent tabs only after validating the whole snapshot. Open new windows
    // last, once the owner is visible, so native previews have a live surface.
    /// <summary>Restore known panels from saved groups.</summary>
    internal void LoadGroups(string file)
    {
        var layout = DockLayout.Load(file, Counts);
        // Map stored panel identities back to live controls.
        Tab Resolve(DockTab entry) => targets[entry.Home].original[entry.Panel];
        ResetGroups();
        try
        {
            for (int i = 0; i < targets.Length; i++)
                foreach (var entry in layout.Groups[i])
                    Move(Resolve(entry), targets[i], targets[i].items.Count);
            foreach (var entry in layout.Groups.SelectMany(g => g).Reverse().Where(e => e.Floating))
            {
                var tab = Resolve(entry);
                var window = tab.Home.Float(tab);
                window.Width = entry.Width;
                window.Height = entry.Height;
            }
            foreach (var entry in layout.Groups.SelectMany(g => g).Where(e => e.Closed))
            {
                var tab = Resolve(entry);
                tab.Home.Close(tab);
            }
            foreach (var entry in layout.Groups.SelectMany(g => g).Where(e => e.Active))
            {
                var tab = Resolve(entry);
                tab.Group.Activate(tab);
            }
        }
        catch { ResetGroups(); throw; }
    }
}

internal sealed partial class Workspace
{
    /// <summary>Locate persisted dock state and keep smoke runs independent of user preferences.</summary>
    private static void DockState(Action<string> action, bool load)
    {
        if (App.Smoke) return;
        try
        {
            string file = Path.Combine(OakPaths.Current.State, "panels-v1.json");
            if (!load || File.Exists(file)) action(file);
        }
        // A bad preference or read-only state directory must not block saving
        // the project, closing the window or opening a recovery journal.
        catch (Exception error) { Console.Error.WriteLine($"Panel layout: {error.Message}"); }
    }
}
