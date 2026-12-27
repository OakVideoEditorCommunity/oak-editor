using Quercus;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

internal sealed partial class Workspace
{
    /// <summary>Exercise parent navigation and breadcrumb selection.</summary>
    private void VerifyBinNavigation()
    {
        ulong? originalFolder = (bins.SelectedItem as Folder)?.Id;
        bool originalGrid = gridMedia;
        double originalWidth = binNavigation.Width;
        bool originalLight = preferences.Light;
        long originalHistory = EditHistory.Position;
        string suffix = Guid.NewGuid().ToString("N");
        string parentName = $"Navigation parent {suffix}";
        string childName = $"Navigation child {suffix}";
        ulong parentId = 0, childId = 0;

        // Find path buttons in display order.
        Button[] Breadcrumbs() => binBreadcrumbs.Children.OfType<Button>().ToArray();
        // Check the current directory identity.
        void ExpectFolder(ulong? id, string stage)
        {
            if ((bins.SelectedItem as Folder)?.Id != id)
                throw new Exception($"Bin navigation selection: {stage}");
        }
        // Compare the breadcrumb chain against the expected path.
        void ExpectTrail(params string[] expected)
        {
            string[] actual = Breadcrumbs().Select(button => button.Content as string ?? "").ToArray();
            if (!actual.SequenceEqual(expected))
                throw new Exception($"Bin breadcrumb path: {string.Join(" / ", actual)}");
        }
        // Check the navigation control appearance.
        static void ExpectStyle(Button button, string stage)
        {
            if (button.Background != Brushes.Transparent || button.Foreground != Panels.Text ||
                !Equals(button.Resources["ButtonBackgroundPointerOver"], Panels.ControlHover) ||
                !Equals(button.Resources["ButtonBackgroundPressed"], Panels.ControlPressed) ||
                !Equals(button.Resources["ButtonForegroundPointerOver"], Panels.Text))
                throw new Exception($"Bin navigation theme: {stage}");
        }
        // Verify consistent styling across the path.
        void ExpectStyles(string stage)
        {
            ExpectStyle(binParent, stage);
            foreach (var button in Breadcrumbs()) ExpectStyle(button, stage);
        }
        // Ensure navigation leaves document contents intact.
        void ExpectUnchanged(long revision, long position, string stage)
        {
            if (document.Revision != revision || EditHistory.Position != position)
                throw new Exception($"Bin navigation edited the document: {stage}");
        }

        try
        {
            Change(() => document.NewFolder(parentName));
            parentId = document.BinEntries.Single(entry => entry.Folder == parentName && entry.Parent == null).Id;
            Change(() => document.NewFolder(childName, parentId));
            childId = document.BinEntries.Single(entry => entry.Folder == childName && entry.Parent == parentId).Id;
            // A moved clip belongs only to its immediate folder in both layouts.
            ulong source = binSources.Single().Id;
            Change(() => document.EditBin([source], childId));
            foreach (bool grid in new[] { false, true })
            {
                SetBrowser(grid);
                foreach (ulong? location in new ulong?[] { null, parentId, childId })
                {
                    SelectBinFolder(location);
                    if (mediaButtons.ContainsKey(source) != (location == childId))
                        throw new Exception("Media escaped its immediate bin");
                }
            }
            Change(document.Undo);
            SetBrowser(originalGrid);
            SelectBinFolder(null);
            long revision = document.Revision;
            long position = EditHistory.Position;

            SelectBinFolder(null);
            ExpectFolder(null, "All root");
            ExpectTrail(Labels.AllMedia);
            if (binParent.IsEnabled) throw new Exception("Bin parent enabled at root");
            if (AutomationProperties.GetName(binParent) != Labels.ParentFolder ||
                !Equals(ToolTip.GetTip(binParent), Labels.ParentFolder))
                throw new Exception("Bin parent localization or automation name");
            ExpectUnchanged(revision, position, "root");

            SelectBinFolder(childId);
            ExpectFolder(childId, "nested selection");
            ExpectTrail(Labels.AllMedia, parentName, childName);
            if (!binParent.IsEnabled) throw new Exception("Bin parent disabled in nested folder");
            ExpectStyles("nested");
            ClickEffectItem(Breadcrumbs()[1]);
            ExpectFolder(parentId, "ancestor breadcrumb");
            ExpectTrail(Labels.AllMedia, parentName);
            SelectBinFolder(childId);
            ClickEffectItem(Breadcrumbs()[0]);
            ExpectFolder(null, "root breadcrumb");
            ExpectTrail(Labels.AllMedia);
            if (binParent.IsEnabled) throw new Exception("Bin parent enabled after root breadcrumb");

            SelectBinFolder(childId);
            ClickEffectItem(binParent);
            ExpectFolder(parentId, "parent from child");
            ExpectTrail(Labels.AllMedia, parentName);
            ClickEffectItem(binParent);
            ExpectFolder(null, "parent from top-level folder");
            ExpectTrail(Labels.AllMedia);
            if (binParent.IsEnabled) throw new Exception("Bin parent enabled after parent navigation");

            foreach (bool grid in new[] { false, true })
            {
                SelectBinFolder(childId);
                SetBrowser(grid);
                ExpectFolder(childId, grid ? "grid mode" : "list mode");
                ExpectTrail(Labels.AllMedia, parentName, childName);
                SelectBinFolder(null);
                DoubleClickEffectItem(folderButtons[parentId]);
                ExpectFolder(parentId, grid ? "grid parent folder" : "list parent folder");
                DoubleClickEffectItem(folderButtons[childId]);
                ExpectFolder(childId, grid ? "grid child folder" : "list child folder");
                ExpectTrail(Labels.AllMedia, parentName, childName);
            }
            ExpectUnchanged(revision, position, "breadcrumbs and browser modes");

            binNavigation.Width = 112;
            UpdateLayout();
            UpdateLayout();
            if (binPathScroll.HorizontalScrollBarVisibility != ScrollBarVisibility.Auto ||
                binPathScroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                throw new Exception("Bin breadcrumb scroll configuration");
            double maximum = binPathScroll.Extent.Width - binPathScroll.Viewport.Width;
            if (binPathScroll.Viewport.Width <= 0 || maximum <= 0)
                throw new Exception("Narrow bin navigation has no horizontal overflow");
            binPathScroll.Offset = new Vector(maximum, binPathScroll.Offset.Y);
            UpdateLayout();
            if (binPathScroll.Offset.X <= 0) throw new Exception("Bin breadcrumb horizontal scrolling");
            ClickEffectItem(binParent);
            ExpectFolder(parentId, "parent in narrow panel");
            ExpectTrail(Labels.AllMedia, parentName);
            ExpectUnchanged(revision, position, "narrow panel");

            SelectBinFolder(childId);
            foreach (bool light in new[] { true, false })
            {
                SetLightTheme(light);
                UpdateLayout();
                ExpectFolder(childId, light ? "light theme" : "dark theme");
                ExpectTrail(Labels.AllMedia, parentName, childName);
                ExpectStyles(light ? "light" : "dark");
            }
            ExpectUnchanged(revision, position, "themes");

            Change(document.Undo);
            if (EditHistory.Position != position - 1 ||
                document.BinEntries.Any(entry => entry.Id == childId))
                throw new Exception("Bin navigation undo fixture");
            ExpectFolder(null, "undo removed current folder");
            ExpectTrail(Labels.AllMedia);
            if (binParent.IsEnabled) throw new Exception("Bin parent enabled after undo removed current folder");
        }
        finally
        {
            binNavigation.Width = originalWidth;
            while (EditHistory.Position > originalHistory) Change(document.Undo);
            SetBrowser(originalGrid);
            SetLightTheme(originalLight);
            SelectBinFolder(originalFolder);
            UpdateLayout();
        }
    }
}
