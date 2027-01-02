using Avalonia;
using Avalonia.Controls;
using Oak.Application;

internal sealed partial class Panels
{
    private Func<GridLength[]>? readTracks;
    private Action<GridLength[]>? writeTracks;
    private GridLength[] defaults = [];

    internal void TrackSizes(Grid top, Grid root, int row, Grid? split = null)
    {
        var cols = top.ColumnDefinitions;
        var rows = root.RowDefinitions;
        readTracks = () => [cols[0].Width, cols[2].Width, cols[4].Width,
            rows[row].Height, rows[row+2].Height,
            .. split == null ? Array.Empty<GridLength>() : new[] { split.ColumnDefinitions[0].Width, split.ColumnDefinitions[2].Width }];
        defaults = readTracks();
        writeTracks = sizes =>
        {
            for (int i = 0; i < 3; i++)
                if (cols[i*2].Width.Value > 0 && sizes[i].Value > 0) cols[i*2].Width = sizes[i];
            if (rows[row].Height.Value > 0 && rows[row+2].Height.Value > 0 && sizes[3].Value > 0 && sizes[4].Value > 0)
            {
                rows[row].Height = sizes[3];
                rows[row+2].Height = sizes[4];
            }
            if (split != null && sizes[5].Value > 0 && sizes[6].Value > 0 && split.ColumnDefinitions[1].Width.Value > 0)
            {
                split.ColumnDefinitions[0].Width = sizes[5];
                split.ColumnDefinitions[2].Width = sizes[6];
            }
        };
    }

    private int[] Counts => targets.Select(group => group.original.Count).ToArray();

    /// <summary>Serialize panel membership and layout for the next workspace.</summary>
    internal void SaveGroups(string file)
    {
        // Capture one group without retaining its controls.
        DockTab[] Snapshot(Panels group)
        {
            var owned = group.order.Where(tab => targets.Any(g => g.original.Contains(tab))).ToArray();
            var active = owned.Contains(group.active) ? group.active :
                owned.FirstOrDefault(tab => !tab.Closed && tab.Floating == null);
            return owned.Select(tab =>
            {
                int home = Array.IndexOf(targets, tab.Home);
                if (tab.Floating is not { } window) return new DockTab(home, tab.Id, tab == active, Closed: tab.Closed);
                return new DockTab(home, tab.Id, false,
                    Math.Clamp((int)window.ClientSize.Width, 240, 16384),
                    Math.Clamp((int)window.ClientSize.Height, 160, 16384), tab.Closed);
            }).ToArray();
        }
        new DockLayout(1, targets.Select(Snapshot).ToArray())
        {
            Tracks = readTracks?.Invoke().Select(t => t.IsStar ? t.Value : -t.Value).ToArray()
        }.Save(file, Counts);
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
            if (layout.Tracks is { } tracks && tracks.Length == defaults.Length)
                writeTracks?.Invoke(tracks.Select(n => n > 0 ? new GridLength(n,GridUnitType.Star) : new GridLength(-n)).ToArray());
        }
        catch { ResetGroups(); throw; }
    }
}

internal sealed partial class Workspace
{
    /// <summary>Locate persisted dock state and keep smoke runs independent of user preferences.</summary>
    private void InstallPresets(MenuItem menu, Panels? root, string scope)
    {
        Panels Current() => root ?? effectsPanels[0];
        foreach (var slot in new[] { "A", "B" })
        {
            var file = Path.Combine(OakPaths.Current.State, $"{scope}-preset-{slot}.json");
            var preset = new MenuItem { Header = Local("布局预设 ", "Layout preset ") + slot };
            preset.Items.Add(Item(Local("保存当前布局", "Save current layout"), () => Current().SaveGroups(file)));
            preset.Items.Add(Item(Local("应用布局", "Apply layout"), () =>
            {
                if (File.Exists(file)) Current().LoadGroups(file);
                else status.Text = Local("请先保存布局预设", "Save this layout preset first");
            }));
            menu.Items.Add(preset);
        }
    }

    private static void DockState(Action<string> action, bool load, string scope = "edit")
    {
        if (App.Smoke) return;
        try
        {
            string file = Path.Combine(OakPaths.Current.State, scope == "edit" ? "panels-v1.json" : "effects-panels-v1.json");
            if (!load || File.Exists(file)) action(file);
        }
        // A bad preference or read-only state directory must not block saving
        // the project, closing the window or opening a recovery journal.
        catch (Exception error) { Console.Error.WriteLine($"Panel layout: {error.Message}"); }
    }
}
