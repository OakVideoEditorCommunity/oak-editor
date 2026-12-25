using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Quercus;

internal sealed partial class Workspace
{
    private readonly TextBlock managerEmpty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button managerImport = new();
    private Control columnLabels = null!;
    private readonly StackPanel managerAccessories = new() { Spacing = 6 };
    private static IBrush HubInk(string dark, string light) => Brush.Parse(App.Defaults.Light ? light : dark);
    private static IBrush HubMuted => HubInk("#A7B0BD", "#515E72");
    private static IBrush HubLine => HubInk("#363B44", "#D3D9E2");
    private static IBrush HubBlue => HubInk("#85BDFF", "#175CA3");
    private static TextBlock HubLabel(string value, double size = 12) => new()
    {
        Text = value, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Grid HubLineup(string columns, params Control[] controls)
    {
        var panel = new Grid { ColumnDefinitions = new(columns), ColumnSpacing = 10 };
        for (int i = 0; i < controls.Length; i++)
        {
            Grid.SetColumn(controls[i], i);
            panel.Children.Add(controls[i]);
        }
        return panel;
    }

    private static PathIcon HubIcon(string geometry, int size = 15) =>
        new() { Data = StreamGeometry.Parse(geometry), Width = size, Height = size };

    private const string FolderIcon = "M0,3 L7,3 9,5 20,5 20,18 0,18 Z M2,7 L2,16 18,16 18,7 Z";
    private const string FilmIcon = "M0,1 H20 V19 H0 Z M4,4 V16 H16 V4 Z M1,4 V6 H3 V4 Z M1,9 V11 H3 V9 Z M1,14 V16 H3 V14 Z M17,4 V6 H19 V4 Z M17,9 V11 H19 V9 Z M17,14 V16 H19 V14 Z M8,7 L13,10 8,13 Z";
    private const string PlusIcon = "M8,1 H10 V8 H17 V10 H10 V17 H8 V10 H1 V8 H8 Z";

    private static Button HubButton(Button button, string icon, string label, bool primary = false)
    {
        AutomationProperties.SetName(button, label);
        button.Content = HubLineup("Auto,*", HubIcon(icon), HubLabel(label));
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(11, 8);
        button.CornerRadius = new(5);
        if (primary)
        {
            button.Background = Brush.Parse("#226BCC");
            button.Foreground = Brushes.White;
        }
        return button;
    }

    private Control ManagerLayout()
    {
        using var image = typeof(Workspace).Assembly.GetManifestResourceStream("Oak.Manager.Icon")!;
        var brand = HubLabel("Oak", 21);
        brand.FontWeight = FontWeight.SemiBold;
        var logo = new Image { Source = new Bitmap(image), Width = 31, Height = 31 };
        var identity = HubLineup("Auto,*", logo, brand);
        identity.Margin = new Thickness(9, 4, 0, 18);
        TextBlock Section(string text) => new()
        {
            Text = text, Foreground = HubMuted, FontSize = 11, FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(10, 13, 0, 4)
        };
        Button Link(string text, string icon, Action action, string? tip = null)
        {
            var button = HubButton(ActionButton(text, action), icon, text);
            button.Background = Brushes.Transparent;
            ToolTip.SetTip(button, tip ?? text);
            return button;
        }
        Control PriorLibraryLink()
        {
            if (Oak.Application.OakPaths.Current.PriorLibrary is not { } path) return new Border { IsVisible = false };
            return Link(Labels.Translate("ui.ManagerLayout.open_legacy_library", "Open legacy library"), FolderIcon,
                () => opening = RestoreLibrary(explicitPath: path), path);
        }
        var rail = new StackPanel { Spacing = 5, Children =
        {
            identity, Section(Labels.Translate("ui.ManagerLayout.project_libraries", "Project libraries")),
            new Border { Padding = new Thickness(11, 10), CornerRadius = new(5),
                Background = HubInk("#233954", "#DBEBFE"), Child = activeLibrary },
            Link(Labels.Translate("ui.ManagerLayout.open_library", "Open library…"), FolderIcon, () => Pick(Operation.Library), "Ctrl+L"),
            Link(Labels.Translate("ui.ManagerLayout.use_default_library", "Use default library"), "M1,10 L10,1 19,10 V19 H12 V12 H8 V19 H1 Z", () => opening = RestoreLibrary(true)),
            PriorLibraryLink(),
            Link(Labels.Translate("ui.ManagerLayout.connect_remote_library", "Connect remote project library…"), "M0,1 H20 V9 H0 Z M3,4 V6 H6 V4 Z M0,11 H20 V19 H0 Z M3,14 V16 H6 V14 Z", ConnectRemoteLibrary),
            managerAccessories,
            Section(Labels.Translate("ui.ManagerLayout.files", "Files")),
            Link(Labels.Translate("ui.ManagerLayout.open_project_copy", "Open project copy…"), "M2,1 H12 L18,7 V19 H2 Z M4,3 V17 H16 V9 H10 V3 Z", () => Pick(Operation.Open), Labels.Open + "   Ctrl+O"),
            Link(Labels.Translate("ui.ManagerLayout.backups_folder", "Backups folder"), FolderIcon, () =>
            {
                Directory.CreateDirectory(LibraryBackupFolder);
                using var launched = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(LibraryBackupFolder) { UseShellExecute = true });
            })
        }};
        if (!App.NoOpenFx && !EditorSession.OpenFxEnabled) rail.Children.Add(launchPlugins = PluginButton());
        recoverySection = new Expander
        {
            Header = Labels.Translate("ui.ManagerLayout.recover_projects", "Recover projects"), Content = recoveries,
            Margin = new Thickness(0, 14, 0, 0), IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        rail.Children.Add(recoverySection);
        var sidebar = new Border
        {
            Background = HubInk("#202329", "#EBEFF5"), BorderBrush = HubLine, BorderThickness = new(0, 0, 1, 0),
            Padding = new Thickness(12, 19), Child = new ScrollViewer { Content = rail }
        };
        var titleText = HubLabel(ManagerText("title", Local("项目管理器", "Project manager")), 21);
        titleText.FontWeight = FontWeight.SemiBold;
        var create = HubButton(ActionButton(Labels.NewProject, () => opening = NewProject(), "Ctrl+N"),
            PlusIcon, Labels.NewProject, true);
        create.Tag = "manager-create";
        HubButton(managerImport, "M9,0 H11 V9 L15,5 17,7 10,14 3,7 5,5 9,9 Z M1,13 H3 V17 H17 V13 H19 V19 H1 Z",
            Labels.Translate("ui.ManagerLayout.import_ove", "Import OVE"));
        managerImport.Click += (_, _) => { if (targetLibrary is { } target) Try(() => opening = ImportLibrary(target.Path)); };
        managerImport.IsEnabled = false;
        var heading = HubLineup("*,Auto,Auto", titleText, managerImport, create);
        var footer = HubLineup("*,Auto,Auto,Auto,Auto", projectSelection, projectRename, projectDuplicate, projectDelete, projectOpen);
        projectOpen.MinWidth = 88;
        projectOpen.HorizontalContentAlignment = HorizontalAlignment.Center;
        projectOpen.Background = Brush.Parse("#226BCC");
        projectOpen.Foreground = Brushes.White;
        projectDelete.Foreground = HubInk("#FDA8A8", "#A02328");
        projectSelection.TextWrapping = TextWrapping.NoWrap;
        projectSelection.TextTrimming = TextTrimming.CharacterEllipsis;
        projectSelection.Foreground = HubMuted;
        ToolTip.SetTip(managerImport, Labels.Translate("ui.ManagerLayout.import_writes_to_this_library_and", "Import writes to this library and may upgrade its format"));
        var list = new Grid { Children = { new ScrollViewer { Content = projects }, managerEmpty } };
        managerEmpty.Foreground = HubMuted;
        managerEmpty.Text = Labels.Translate("ui.ManagerLayout.open_a_library_or_create_a", "Open a library or create a project");
        var bar = new Border { BorderBrush = HubLine, BorderThickness = new(0, 1, 0, 0),
            Padding = new Thickness(0, 14, 0, 0), Child = footer };
        var main = new Grid { RowDefinitions = new("Auto,Auto,*,Auto"), RowSpacing = 16,
            Margin = new Thickness(24, 23, 24, 16), Children = { heading, projectHub, list, bar } };
        Grid.SetRow(projectHub, 1);
        Grid.SetRow(list, 2);
        Grid.SetRow(bar, 3);
        var root = HubLineup("214,*", sidebar, main);
        root.ColumnSpacing = 0;
        root.Background = HubInk("#17191E", "#FAFBFD");
        UpdateProjectSelection();
        return root;
    }

    private Expander recoverySection = null!;

    private Control ManagerColumns()
    {
        var labels = HubLineup("*,150,24", HubLabel(ManagerText("col.name", Local("名称", "Name"))),
            HubLabel(ManagerText("col.modified", Local("修改时间", "Modified"))), new Border());
        labels.Margin = new Thickness(13, 0, 13, 7);
        foreach (var text in labels.Children.OfType<TextBlock>()) text.Foreground = HubMuted;
        return new Border { Child = labels, BorderBrush = HubLine, BorderThickness = new(0, 0, 0, 1) };
    }

    private void RenderProject(ProjectHubRow row)
    {
        var button = row.Button;
        var symbol = HubIcon(FilmIcon, projectGridLayout ? 30 : 18);
        symbol.Foreground = HubBlue;
        var name = HubLabel(row.Name, 13);
        name.FontWeight = FontWeight.SemiBold;
        var stamp = HubLabel(row.Modified is >= 0 and <= 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds(row.Modified.Value).ToLocalTime().ToString("yyyy-MM-dd  HH:mm") : "—");
        stamp.Foreground = HubMuted;
        var more = new Button { Content = "•••", Background = Brushes.Transparent, Padding = new Thickness(3),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        string actions = Labels.Translate("ui.ManagerLayout.project_actions", "Project actions");
        ToolTip.SetTip(more, actions);
        AutomationProperties.SetName(more, actions);
        more.Click += (_, e) => { e.Handled = true; SelectProject(row); button.ContextMenu?.Open(button); };
        Control content;
        if (projectGridLayout)
        {
            var cover = new Border { Background = HubInk("#202B39", "#E3EDF8"), Height = 74, CornerRadius = new(4), Child = symbol };
            content = new StackPanel { Spacing = 5, Children = { cover, HubLineup("*,24", name, more), stamp } };
        }
        else content = HubLineup("Auto,*,150,24", symbol, name, stamp, more);
        if (row.Summary != null)
        {
            var summary = HubLabel(row.Summary, 11);
            summary.Foreground = HubMuted;
            summary.TextWrapping = TextWrapping.Wrap;
            summary.TextTrimming = TextTrimming.None;
            if (!projectGridLayout) summary.Margin = new Thickness(28, 0, 0, 0);
            content = new StackPanel { Spacing = 5, Children = { content, summary } };
        }
        button.VerticalContentAlignment = VerticalAlignment.Top;
        button.Content = content;
    }
}
