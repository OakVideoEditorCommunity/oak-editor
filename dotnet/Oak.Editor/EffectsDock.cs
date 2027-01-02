using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Input;
using OakEffects;

internal sealed partial class Workspace
{
    private sealed record GraphDrag(Workspace Owner,string Id);
    private static readonly DataFormat<GraphDrag> GraphFormat = DataFormat.CreateInProcessFormat<GraphDrag>("oak-graph-effect");
    private EffectBrowser? effectsBrowser;
    private Panels[] effectsPanels = [];
    private static readonly string[] PanelTitles = ["Layers", "Composition", "Inspector", "Timeline"];

    private void InstallEffectsDock(EffectsView view)
    {
        view.PreviewPane.SizeChanged += (_,e) =>
        {
            var width = e.NewSize.Width;
            view.ViewerDimensions.IsVisible = width >= 540;
            view.ViewerTimecode.IsVisible = width >= 510;
            view.TransportGrid.ColumnDefinitions[0].Width = width >= 510 ? GridLength.Star : new GridLength(0);
            view.TransportGrid.ColumnDefinitions[2].Width = width >= 510 ? GridLength.Star : GridLength.Auto;
        };
        var flow = new FlowPanel(view);
        var graphTab = new DockContent { Content=flow };
        graphTab.PropertyChanged += (_,e) =>
        {
            if (e.Property == Control.IsVisibleProperty && !graphTab.IsVisible) flow.Board.Preview(false);
        };
        view.RevealPreview = () => effectsPanels[1].FocusPanel(0);
        view.ShowGraph = () => { effectsPanels[4].FocusPanel(0); flow.Board.Focus(); };
        void DropMedia(Control target, DragEventArgs e, bool drop)
        {
            if (e.DataTransfer.TryGetValue(GraphFormat) is { } fx && fx.Owner == this)
            {
                int row = target == view.Tracks ? view.Tracks.LayerAt(e.GetPosition(target).Y)
                    : target == view.LayerList && (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors()
                        .OfType<ListBoxItem>().FirstOrDefault()?.DataContext is LayerRow item ? item.Index : -1;
                if (target != flow.Board && row < 0) return;
                e.DragEffects = DragDropEffects.Copy;
                e.Handled = true;
                if (!drop) return;
                if (target == flow.Board) flow.Board.DropEffect(fx.Id,e.GetPosition(flow.Board));
                else
                {
                    view.Model.SelectOnly(row);
                    view.ApplyLibraryEffect(fx.Id);
                }
                return;
            }
            if (e.DataTransfer.TryGetValue(SceneFormat) is { } scene && scene.Document == document &&
                !picking && scene.Keys.Length == 1 && scene.Keys[0] != view.Model.SceneKey)
            {
                int index = view.Model.FindScene(scene.Keys[0]);
                if (index < 0) return;
                e.DragEffects = DragDropEffects.Copy;
                e.Handled = true;
                if (drop) Try(() => view.Model.Nest(index));
                return;
            }
            if (e.DataTransfer.TryGetValue(MediaFormat) is not { } data || data.Owner != this ||
                data.Document != document || picking) return;
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
            if (drop) view.AttachSources(data.Sources,false,false);
        }
        foreach (var target in new Control[] { view.PreviewPane,view.Tracks,view.LayerList,flow.Board })
        {
            DragDrop.SetAllowDrop(target,true);
            DragDrop.AddDragOverHandler(target,(_,e) => DropMedia(target,e,false));
            DragDrop.AddDropHandler(target,(_,e) => DropMedia(target,e,true));
        }
        effectsBrowser = new EffectBrowser { Selected=view.ApplyLibraryEffect,
            DragSource=b => WireDrag(b,() => DataTransferItem.Create(GraphFormat,new GraphDrag(this,(string)b.Tag!))) };
        flow.Board.SearchEffects = () =>
        {
            effectsPanels[2].FocusPanel(1);
            effectsBrowser.Search.Focus();
            effectsBrowser.Search.SelectAll();
        };
        view.LibraryUsed = effectsBrowser.Used;
        effectsBrowser.SetCatalog(view.Catalog());
        Control[] children = [view.LayersPane,view.PreviewPane,view.InspectorPane,view.TimelinePane];
        effectsPanels = new Panels[children.Length+1];
        for (int i=0; i<children.Length; i++)
        {
            var pane = children[i];
            // Preserve the compiled bindings when the tab changes its logical parent.
            pane.DataContext = view.Model;
            var grid = i == 3 ? view.DockRoot : view.DockTop;
            grid.Children.Remove(pane);
            var content = new DockContent { Content=pane, DataContext=view.Model };
            var group = effectsPanels[i] = i == 2
                ? new Panels((L.T(PanelTitles[i]),content),(L.T("Effects"),new DockContent { Content=effectsBrowser }))
                : i == 0 ? new Panels((L.T(PanelTitles[i]),content),(Labels.Project,effectsBin))
                : new Panels((L.T(PanelTitles[i]),content));
            if (i == 1) grid = view.FlowSplit;
            else if (i == 3) Grid.SetRow(group,3);
            else Grid.SetColumn(group,i*2);
            grid.Children.Add(group);
        }
        var graph = effectsPanels[4] = new Panels((L.T("Node graph"),graphTab));
        Grid.SetColumn(graph,2);
        view.FlowSplit.Children.Add(graph);
        var split = view.FlowSplit.ColumnDefinitions;
        GridLength previewWidth = GridLength.Star, graphWidth = GridLength.Star;
        bool wasSplit = false;
        foreach (var divider in new[] { view.FlowDivider,view.LayerDivider,view.InspectorDivider,view.TimelineDivider })
            BindSplitter(divider);
        var columns = view.DockTop.ColumnDefinitions;
        var rows = view.DockRoot.RowDefinitions;
        GridLength[] widths = [columns[0].Width,columns[2].Width,columns[4].Width];
        var height = rows[3].Height;
        void Resize()
        {
            bool preview = effectsPanels[1].HasTabs;
            bool center = preview || graph.HasTabs;
            bool both = preview && graph.HasTabs;
            if (wasSplit && !both)
            {
                previewWidth = split[0].Width;
                graphWidth = split[2].Width;
            }
            if (!both || !wasSplit)
            {
                split[0].MinWidth = split[2].MinWidth = both ? 140 : 0;
                split[0].Width = both ? previewWidth : preview ? GridLength.Star : new GridLength(0);
                split[1].Width = new GridLength(both ? 6 : 0);
                split[2].Width = both ? graphWidth : graph.HasTabs ? GridLength.Star : new GridLength(0);
                view.FlowDivider.IsVisible = both;
                effectsPanels[1].IsVisible = preview;
                graph.IsVisible = graph.HasTabs;
            }
            wasSplit = both;
            for (int i=0;i<3;i++)
            {
                var col = columns[i*2];
                bool shown = i == 1 ? center : effectsPanels[i].HasTabs;
                col.MinWidth = shown ? 148 : 0;
                if (!shown && col.Width != new GridLength(0))
                {
                    widths[i] = col.Width;
                    col.Width = new GridLength(0);
                }
                if (shown && col.Width == new GridLength(0)) col.Width = widths[i];
            }
            bool top = center || effectsPanels.Take(3).Any(p => p.HasTabs);
            bool timeline = effectsPanels[3].HasTabs;
            rows[1].MinHeight = top ? 130 : 0;
            rows[3].MinHeight = timeline ? 110 : 0;
            if (rows[3].Height.IsAbsolute && rows[3].Height.Value > 0) height = rows[3].Height;
            rows[3].Height = !timeline ? new GridLength(0) : top ? height : GridLength.Star;
            rows[1].Height = top ? GridLength.Star : new GridLength(0);
            view.LayerDivider.IsVisible = effectsPanels[0].HasTabs && center;
            view.InspectorDivider.IsVisible = center && effectsPanels[2].HasTabs;
            view.TimelineDivider.IsVisible = timeline && top;
        }
        foreach (var group in effectsPanels) group.Configure(this,effectsPanels,Resize,view);
        view.ToggleGraph = () =>
        {
            if (graph.IsOpen(0) && flow.Board.IsEffectivelyVisible)
            {
                flow.Board.Preview(false);
                graph.ClosePanel(0);
            }
            else view.ShowGraph();
        };
        graph.ClosePanel(0);
        Resize();
        effectsPanels[0].TrackSizes(view.DockTop,view.DockRoot,1,view.FlowSplit);
    }
}
