using Avalonia.Controls;
using OakEffects;

internal sealed partial class Workspace
{
    private Panels[] effectsPanels = [];
    private static readonly string[] PanelTitles = ["Layers", "Composition", "Inspector", "Timeline"];

    private void InstallEffectsDock(EffectsView view)
    {
        Control[] children = [view.LayersPane,view.PreviewPane,view.InspectorPane,view.TimelinePane];
        effectsPanels = new Panels[children.Length];
        for (int i=0; i<children.Length; i++)
        {
            var pane = children[i];
            // Preserve the compiled bindings when the tab changes its logical parent.
            pane.DataContext = view.Model;
            var grid = i == 3 ? view.DockRoot : view.DockTop;
            grid.Children.Remove(pane);
            var group = effectsPanels[i] = new Panels((L.T(PanelTitles[i]),pane));
            if (i == 3) Grid.SetRow(group,3);
            else Grid.SetColumn(group,i*2);
            grid.Children.Add(group);
        }
        foreach (var divider in new[] { view.LayerDivider,view.InspectorDivider,view.TimelineDivider })
            BindSplitter(divider);
        var columns = view.DockTop.ColumnDefinitions;
        var rows = view.DockRoot.RowDefinitions;
        GridLength[] widths = [columns[0].Width,columns[2].Width,columns[4].Width];
        var height = rows[3].Height;
        void Resize()
        {
            for (int i=0;i<3;i++)
            {
                var col = columns[i*2];
                bool shown = effectsPanels[i].HasTabs;
                col.MinWidth = shown ? 148 : 0;
                if (!shown && col.Width != new GridLength(0))
                {
                    widths[i] = col.Width;
                    col.Width = new GridLength(0);
                }
                if (shown && col.Width == new GridLength(0)) col.Width = widths[i];
            }
            bool top = effectsPanels.Take(3).Any(p => p.HasTabs);
            bool timeline = effectsPanels[3].HasTabs;
            rows[1].MinHeight = top ? 130 : 0;
            rows[3].MinHeight = timeline ? 110 : 0;
            if (rows[3].Height.IsAbsolute && rows[3].Height.Value > 0) height = rows[3].Height;
            rows[3].Height = !timeline ? new GridLength(0) : top ? height : GridLength.Star;
            rows[1].Height = top ? GridLength.Star : new GridLength(0);
            view.LayerDivider.IsVisible = effectsPanels[0].HasTabs && effectsPanels[1].HasTabs;
            view.InspectorDivider.IsVisible = effectsPanels[1].HasTabs && effectsPanels[2].HasTabs;
            view.TimelineDivider.IsVisible = timeline && top;
        }
        foreach (var group in effectsPanels) group.Configure(this,effectsPanels,Resize,view);
        Resize();
    }
}
