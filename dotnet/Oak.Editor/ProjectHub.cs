using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private sealed record ProjectHubRow(Button Button, string Name, string Uuid, long? Modified)
    {
        internal string? Summary { get; set; }
    }

    private const int DuplicateProjectAction = 0;
    private const int RenameProjectAction = 1;
    private const int DeleteProjectAction = 3;
    private readonly List<ProjectHubRow> projectRows = [];
    private readonly List<ProjectHubRow> visibleProjectRows = [];
    private Control? projectHeader;
    private ProjectHubRow? selectedProject;
    private Control projectHub = null!;
    private TextBlock activeLibrary = null!;
    private TextBlock projectSelection = null!;
    private TextBlock projectCount = null!;
    private TextBox projectSearch = null!;
    private ComboBox projectSort = null!;
    private Button projectOpen = null!;
    private Button projectRename = null!;
    private Button projectDuplicate = null!;
    private Button projectDelete = null!;
    private Button projectListMode = null!;
    private Button projectGridMode = null!;
    private bool projectGridLayout;

    private static string ManagerText(string key, string fallback) =>
        Labels.Translate("manager." + key, fallback);

    private Button ProjectActionButton(string key, string zh, string en, string tag, Action action)
    {
        string text = ManagerText(key, Local(zh, en));
        var button = ActionButton(text, action);
        button.Tag = tag;
        AutomationProperties.SetName(button, text);
        return button;
    }

    private void BuildProjectHub()
    {
        string search = ManagerText("search", Local("搜索项目名称", "Search projects"));
        string sort = ManagerText("sort", Local("排序", "Sort"));
        activeLibrary = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = HubMuted
        };
        projectSelection = new TextBlock { TextWrapping = TextWrapping.Wrap };
        projectCount = new TextBlock
        {
            Foreground = HubMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 0, 0)
        };
        projectSearch = new TextBox { Tag = "project-search", MinWidth = 100, Width = 260, HorizontalAlignment = HorizontalAlignment.Right, PlaceholderText = search };
        projectSort = new ComboBox
        {
            Tag = "project-sort",
            Width = 146,
            ItemsSource = new[]
            {
                ManagerText("sort.recent", Local("最近修改", "Recently modified")),
                ManagerText("sort.name_asc", Local("名称（升序）", "Name (A–Z)")),
                ManagerText("sort.name_desc", Local("名称（降序）", "Name (Z–A)"))
            },
            SelectedIndex = 0
        };
        AutomationProperties.SetName(projectSearch, search);
        AutomationProperties.SetName(projectSort, sort);
        AutomationProperties.SetName(projects, Labels.Translate("ui.ProjectHub.projects", "Projects"));

        projectOpen = ProjectActionButton("open", "打开 / 编辑", "Open / Edit", "project-open", () => OpenProject(selectedProject));
        projectRename = ProjectActionButton("rename", "重命名…", "Rename…", "project-rename",
            () => InvokeSelectedProjectAction(RenameProjectAction));
        projectDuplicate = ProjectActionButton("duplicate", "在此库中复制项目", "Duplicate in this library", "project-duplicate",
            () => InvokeSelectedProjectAction(DuplicateProjectAction));
        projectDelete = ProjectActionButton("delete", "删除", "Delete", "project-delete",
            () => InvokeSelectedProjectAction(DeleteProjectAction));
        projectListMode = ProjectActionButton("list", "列表", "List", "project-list", () => SetProjectLayout(false));
        projectGridMode = ProjectActionButton("grid", "网格", "Grid", "project-grid", () => SetProjectLayout(true));
        ToolTip.SetTip(projectOpen, Labels.Translate("ui.ProjectHub.enter_or_double_click_to_open", "Enter or double-click to open"));
        ToolTip.SetTip(projectRename, Labels.Translate("ui.ProjectHub.f2_to_rename", "F2 to rename"));
        ToolTip.SetTip(projectDelete, Labels.Translate("ui.ProjectHub.delete_to_remove_after_confirmation", "Delete to remove after confirmation"));

        projectListMode.Content = HubIcon("M0,1 H4 V5 H0 Z M6,1 H20 V5 H6 Z M0,8 H4 V12 H0 Z M6,8 H20 V12 H6 Z M0,15 H4 V19 H0 Z M6,15 H20 V19 H6 Z");
        projectGridMode.Content = HubIcon("M0,0 H8 V8 H0 Z M11,0 H19 V8 H11 Z M0,11 H8 V19 H0 Z M11,11 H19 V19 H11 Z");
        ToolTip.SetTip(projectListMode, Labels.Translate("ui.ProjectHub.list_view", "List view"));
        ToolTip.SetTip(projectGridMode, Labels.Translate("ui.ProjectHub.grid_view", "Grid view"));
        ToolTip.SetTip(projectSort, sort);
        projectCount.VerticalAlignment = VerticalAlignment.Center;
        projectCount.Margin = default;
        projectCount.TextWrapping = TextWrapping.NoWrap;
        projectCount.TextTrimming = TextTrimming.CharacterEllipsis;
        projectHub = HubLineup("*,Auto,Auto,Auto,Auto", projectCount, projectSearch, projectSort, projectListMode, projectGridMode);
        projectHub.IsVisible = false;
        projectSearch.TextChanged += (_, _) => Try(ApplyProjectView);
        projectSort.SelectionChanged += (_, _) => Try(ApplyProjectView);
    }

    private void BeginProjectHub(Control header, string path)
    {
        projectHeader = header;
        string label = Labels.Translate("ui.NewProjectDialog.active_library", "Active library");
        string display = SafeLibraryDisplay(path);
        activeLibrary.Text = display.Length == 0 ? label : targetLibrary?.Remote == true ? Labels.Translate("ui.NewProjectDialog.remote_library", "Remote library") :
            path == Oak.Application.OakPaths.Current.PriorLibrary ? Labels.Translate("ui.ProjectHub.legacy_library", "Legacy library") :
            path == Oak.Application.OakPaths.Current.Library ? Labels.Translate("ui.ProjectHub.default_library", "Default library") : Path.GetFileName(display);
        ToolTip.SetTip(activeLibrary, display);
        activeLibrary.Foreground = HubBlue;
        managerImport.IsEnabled = true;
        projectHub.IsVisible = true;
    }

    private static string SafeLibraryDisplay(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string value = path.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            !string.IsNullOrEmpty(uri.Scheme) && !uri.IsFile)
        {
            string host = uri.Host;
            if (uri.HostNameType == UriHostNameType.IPv6 && host.Length > 0 &&
                !host.StartsWith("[", StringComparison.Ordinal))
                host = "[" + host + "]";
            string port = uri.IsDefaultPort ? "" : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"{uri.Scheme}://{host}{port}{uri.AbsolutePath}";
        }
        string safe = Regex.Replace(value,
            @"(?i)(^|[;&?&\s])((?:password|passwd|pwd|secret|token|api[_-]?key)\s*=\s*)[^;&\s]+",
            "$1$2***");
        return Regex.Replace(safe, @"(?i)(://[^/@\s]+):[^@\s]+@", "$1:***@");
    }

    private void AddProjectHubAccessory(Control accessory) => managerAccessories.Children.Add(accessory);

    private void AddProjectHubRow(Button button, LibraryEntry entry, long? modified)
    {
        var row = new ProjectHubRow(button, entry.Name, entry.Uuid, modified);
        projectRows.Add(row);
        button.Tag = entry.Uuid;
        button.MinHeight = 36;
        button.Padding = new Thickness(10, 6);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.BorderThickness = new Thickness(1);
        button.CornerRadius = new CornerRadius(5);
        RenderProject(row);
        AutomationProperties.SetName(button, entry.Name);
        ToolTip.SetTip(button, $"{entry.Name}\n{Labels.Translate("ui.ProjectHub.enter_or_double_click_to_open", "Enter or double-click to open")}");
        button.GotFocus += (_, _) => SelectProject(row);
        // Use the system double-click threshold. Consume pointer presses
        // before Button can turn the first release into an Open command.
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Button nested && nested != button) return;
            if (e.Source is Visual visual && visual != button &&
                Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(visual).TakeWhile(v => v != button).Any(v => v is Button)) return;
            SelectProject(row);
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            button.Focus(NavigationMethod.Pointer);
            if (e.ClickCount == 2) Try(() => OpenProject(row));
        }, RoutingStrategies.Tunnel);
        button.AddHandler(KeyDownEvent, (_, e) => { if (e.Source == button) Try(() => ProjectRowKeyDown(row, e)); }, RoutingStrategies.Tunnel);
    }

    private void CompleteProjectHub() => ApplyProjectView();

    private void ClearProjectHub()
    {
        projectRows.Clear();
        visibleProjectRows.Clear();
        managerAccessories.Children.Clear();
        managerImport.IsEnabled = false;
        selectedProject = null;
        projectHeader = null;
        projects.Children.Clear();
        projects.LeadingRows = 1;
        projectHub.IsVisible = false;
        activeLibrary.Text = "";
        ToolTip.SetTip(activeLibrary, null);
        managerEmpty.IsVisible = true;
        managerEmpty.Text = Labels.Translate("ui.ManagerLayout.open_a_library_or_create_a", "Open a library or create a project");
        projectCount.Text = "";
        UpdateProjectSelection();
    }

    private void SetProjectLayout(bool grid)
    {
        if (projectGridLayout == grid) return;
        projectGridLayout = grid;
        foreach (var row in projectRows) RenderProject(row);
        ApplyProjectView();
    }

    private void ApplyProjectView()
    {
        if (!projectHub.IsVisible || projectHeader == null) return;
        string query = projectSearch.Text?.Trim() ?? "";
        IEnumerable<ProjectHubRow> rows = projectRows.Where(row =>
            query.Length == 0 || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Uuid.Contains(query, StringComparison.OrdinalIgnoreCase));
        rows = projectSort.SelectedIndex switch
        {
            1 => rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Uuid, StringComparer.Ordinal),
            2 => rows.OrderByDescending(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(row => row.Uuid, StringComparer.Ordinal),
            _ => rows
        };
        visibleProjectRows.Clear();
        visibleProjectRows.AddRange(rows);

        projects.Children.Clear();
        projects.LeadingRows = 1;
        columnLabels.IsVisible = !projectGridLayout;
        managerEmpty.IsVisible = visibleProjectRows.Count == 0;
        managerEmpty.Text = query.Length == 0 ? Labels.Translate("ui.ProjectHub.no_projects_yet", "No projects yet") : Labels.Translate("ui.ProjectHub.no_matching_projects", "No matching projects");
        projects.Children.Add(projectHeader);
        foreach (var row in visibleProjectRows) projects.Children.Add(row.Button);
        projects.SetGrid(projectGridLayout);
        if (selectedProject == null || !visibleProjectRows.Contains(selectedProject))
            selectedProject = visibleProjectRows.FirstOrDefault();
        UpdateProjectSelection();

        projectCount.Text = query.Length == 0 ? Labels.Format("ui.ProjectHub.0_projects", "{0} projects", projectRows.Count)
            : $"{visibleProjectRows.Count} / {projectRows.Count}";
    }

    private void SelectProject(ProjectHubRow row)
    {
        if (!projectRows.Contains(row) || !projects.Children.Contains(row.Button)) return;
        selectedProject = row;
        UpdateProjectSelection();
    }

    private void UpdateProjectSelection()
    {
        foreach (var row in projectRows)
        {
            bool chosen = ReferenceEquals(row, selectedProject);
            row.Button.Background = chosen ? HubInk("#253B55", "#DFEDFF") : HubInk("#21242B", "#F0F3F8");
            row.Button.BorderBrush = chosen ? HubInk("#569DEB", "#2670B7") : Brushes.Transparent;
        }
        if (selectedProject == null)
            projectSelection.Text = Labels.Translate("ui.ProjectHub.no_project_selected", "No project selected");
        else
        {
            string label = ManagerText("selected", Local("已选择项目", "Selected project"));
            projectSelection.Text = label.Contains("{name}", StringComparison.Ordinal)
                ? label.Replace("{name}", selectedProject.Name)
                : label + ": " + selectedProject.Name;
        }
        bool enabled = selectedProject != null && projects.Children.Contains(selectedProject.Button);
        projectOpen.IsEnabled = projectRename.IsEnabled = projectDuplicate.IsEnabled = projectDelete.IsEnabled = enabled;
        projectListMode.Background = projectGridLayout ? Brushes.Transparent : Panels.Accent;
        projectGridMode.Background = projectGridLayout ? Panels.Accent : Brushes.Transparent;
    }

    private void OpenProject(ProjectHubRow? row)
    {
        if (row == null || !projects.Children.Contains(row.Button)) return;
        SelectProject(row);
        row.Button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private void InvokeSelectedProjectAction(int action)
    {
        if (selectedProject != null) InvokeProjectAction(selectedProject, action);
    }

    private void InvokeProjectAction(ProjectHubRow row, int action)
    {
        if (!projects.Children.Contains(row.Button)) return;
        SelectProject(row);
        var item = FindProjectActionItem(row, action);
        if (item != null && item.IsEnabled)
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static MenuItem? FindProjectActionItem(ProjectHubRow row, int action) =>
        row.Button.ContextMenu?.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Tag, action));

    private void ProjectRowKeyDown(ProjectHubRow row, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Enter:
                OpenProject(row);
                e.Handled = true;
                return;
            case Key.Space:
                SelectProject(row);
                e.Handled = true;
                return;
            case Key.F2:
                InvokeProjectAction(row, RenameProjectAction);
                e.Handled = true;
                return;
            case Key.Delete:
                InvokeProjectAction(row, DeleteProjectAction);
                e.Handled = true;
                return;
        }
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End)) return;
        int current = visibleProjectRows.IndexOf(row);
        if (current < 0) return;
        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => visibleProjectRows.Count - 1,
            Key.Up => current - (projectGridLayout ? projects.Columns : 1),
            Key.Down => current + (projectGridLayout ? projects.Columns : 1),
            Key.Left => current - 1,
            _ => current + 1
        };
        next = Math.Clamp(next, 0, visibleProjectRows.Count - 1);
        var destination = visibleProjectRows[next];
        SelectProject(destination);
        destination.Button.Focus();
        e.Handled = true;
    }
}

internal sealed class ProjectHubPanel : Panel
{
    private const double TileWidth = 220;
    private readonly List<double> lineHeights = [];
    private const double Gap = 6;
    private bool grid;

    internal int LeadingRows { get; set; } = 1;
    internal int Columns { get; private set; } = 1;

    internal void SetGrid(bool value)
    {
        if (grid == value) return;
        grid = value;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : 900;
        double height = 0;
        int leading = Math.Min(LeadingRows, Children.Count);
        for (int i = 0; i < leading; i++)
        {
            var child = Children[i];
            child.Measure(new Size(width, double.PositiveInfinity));
            height += child.DesiredSize.Height + Gap;
        }
        var rows = Children.Skip(leading).Where(child => child.IsVisible).ToArray();
        if (grid)
        {
            Columns = Math.Max(1, (int)((width + Gap) / (TileWidth + Gap)));
            // Detail strings wrap differently by locale. Size each line by
            // its tallest tile, rather than clipping the final metadata line.
            lineHeights.Clear();
            double tileWidth = (width - (Columns - 1) * Gap) / Columns;
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].Measure(new Size(tileWidth, double.PositiveInfinity));
                if (i % Columns == 0) lineHeights.Add(0);
                lineHeights[^1] = Math.Max(lineHeights[^1], rows[i].DesiredSize.Height);
            }
            height += lineHeights.Sum() + lineHeights.Count * Gap;
        }
        else
        {
            Columns = 1;
            foreach (var row in rows)
            {
                row.Measure(new Size(width, double.PositiveInfinity));
                height += row.DesiredSize.Height + Gap;
            }
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = Math.Max(0, finalSize.Width);
        double y = 0;
        int leading = Math.Min(LeadingRows, Children.Count);
        for (int i = 0; i < leading; i++)
        {
            var child = Children[i];
            double height = child.DesiredSize.Height;
            child.Arrange(new Rect(0, y, width, height));
            y += height + Gap;
        }
        var rows = Children.Skip(leading).Where(child => child.IsVisible).ToArray();
        if (grid)
        {
            double tileWidth = Math.Max(0, (width - (Columns - 1) * Gap) / Columns);
            for (int i = 0; i < rows.Length; i++)
            {
                int column = i % Columns;
                double lineHeight = lineHeights[i / Columns];
                rows[i].Arrange(new Rect(column * (tileWidth + Gap), y, tileWidth, lineHeight));
                if (column == Columns - 1) y += lineHeight + Gap;
            }
        }
        else
        {
            Columns = 1;
            foreach (var row in rows)
            {
                double height = row.DesiredSize.Height;
                row.Arrange(new Rect(0, y, width, height));
                y += height + Gap;
            }
        }
        return finalSize;
    }
}
