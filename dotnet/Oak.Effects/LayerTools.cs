using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace OakEffects;

public sealed partial class EffectsView
{
    internal Action<ulong>? EditNodeNote;
    ulong? rangeAnchor;
    void SetupLayerTools()
    {
        PanelSearch.Attach(LayersPane, LayerFilter, () => LayerList.ItemCount > 0 ? LayerList : null);
        PanelSearch.Attach(TimelinePane, TrackFilter, () => Tracks);
        PanelSearch.Attach(InspectorPane, InspectorFilter);
        InspectorFilter.TextChanged += (_,_) => InspectorScroll.Offset = default;
        vm.PropertyChanged+=(_,e)=>
        {
            if (e.PropertyName==nameof(Editor.Rows)) RefreshLayers();
            if (e.PropertyName==nameof(Editor.Selection)) SyncLayers();
        };
        LayerFilter.TextChanged+=(_,_)=>{
            RefreshLayers();
            rangeAnchor=null;
            var visible=LayerList.SelectedItems!.OfType<LayerRow>().ToArray();
            if (visible.Length==0) vm.ClearLayerSelection();
            else SelectRows(visible,visible.FirstOrDefault(r=>r.Index==vm.Selection) ?? visible[0]);
        };
        TrackFilter.TextChanged+=(_,_)=>{
            Tracks.Search=TrackFilter.Text?.Trim()??"";
            Tracks.InvalidateMeasure();
            Tracks.InvalidateVisual();
        };
        Magnet.IsCheckedChanged+=(_,_)=>Tracks.Magnetic=Magnet.IsChecked==true;
        LayerList.AddHandler(KeyDownEvent,(_,e)=>
        {
            if (e.Key==Key.F2 && vm.HasLayer) RunCommand("Note");
            else if (e.Key==Key.A && e.KeyModifiers==Cmd)
            {
                var rows=LayerList.Items.OfType<LayerRow>().ToArray();
                if (rows.Length>0) SelectRows(rows,rows[0]);
            }
            else if (e.Key is Key.Up or Key.Down && !e.KeyModifiers.HasFlag(Cmd) && LayerList.ItemCount>0)
            {
                int i=Math.Clamp(LayerList.SelectedIndex+(e.Key==Key.Up?-1:1),0,LayerList.ItemCount-1);
                PickLayer((LayerRow)LayerList.Items[i]!,e.KeyModifiers,false);
                LayerList.ScrollIntoView(i);
            }
            else return;
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        RefreshLayers();
    }

    void RefreshLayers()
    {
        string query=LayerFilter.Text?.Trim()??"";
        LayerList.ItemsSource=vm.Rows.Where(r=>(r.Name+" "+r.Detail).Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        SyncLayers();
    }
    internal void SyncLayers()
    {
        LayerList.SelectedItems!.Clear();
        foreach (var row in LayerList.Items.OfType<LayerRow>())
            if (row.Index<vm.Layers.Count && vm.SelectedNodes.Contains(Editor.NodeId(vm.RowLayer(row.Index))))
                LayerList.SelectedItems.Add(row);
    }
    void SelectRows(IEnumerable<LayerRow> rows,LayerRow active)
    {
        var ids=rows.Select(r=>Editor.NodeId(vm.RowLayer(r.Index))).ToArray();
        vm.SelectOnly(active.Index);
        vm.SelectedNodes.UnionWith(ids);
        SyncLayers();
        vm.RefreshSelection();
    }
    void PickLayer(LayerRow row,KeyModifiers keys,bool context)
    {
        var visible=LayerList.Items.OfType<LayerRow>().ToList();
        int index=visible.IndexOf(row);
        if (context && LayerList.SelectedItems!.Contains(row)) return;
        if (index<0 || row.Index>=vm.Layers.Count) return;
        int anchor=visible.FindIndex(r=>r.Index<vm.Layers.Count && Editor.NodeId(vm.RowLayer(r.Index))==rangeAnchor);
        if (keys.HasFlag(KeyModifiers.Shift) && anchor>=0)
        {
            SelectRows(visible.GetRange(Math.Min(index,anchor),Math.Abs(index-anchor)+1),row);
            return;
        }
        rangeAnchor=Editor.NodeId(vm.RowLayer(row.Index));
        var group=keys.HasFlag(Cmd) ? LayerList.SelectedItems!.OfType<LayerRow>().ToList() : [];
        if (!group.Remove(row)) group.Add(row);
        if (group.Count==0) vm.ClearLayerSelection();
        else SelectRows(group,group[^1]);
    }
}

public sealed partial class Editor
{
    internal void ApplyToSelection()
    {
        var channel=SelectedChannel;
        if (!Specs.Contains(channel.Spec) || !channel.Editable || SelectedNodes.Count<2)
            throw new InvalidOperationException(L.T("Select multiple layers and a basic property"));
        var key=channel.Spec.Id;
        var value=channel.Initial/channel.Spec.Factor;
        EditParameters(ls=>
        {
            foreach (var row in Rows.Where(r=>r.Index!=Selection && SelectedNodes.Contains(NodeId(RowLayer(r.Index)))))
            {
                var target=ls[ls.Count-1-row.Index]!;
                if (target["expressions"]?[key]!=null) throw new InvalidOperationException(L.T("Controlled by an expression"));
                if (!AutoKey && RowKeys(row.Index,key)?.Count is not >0) { SetBase(target,key,value); continue; }
                var keys=Curve(target,key);
                double local=Frame/Fps-row.Start;
                if (keys.Count==0 && local>.5/Fps)
                    Put(keys,new System.Text.Json.Nodes.JsonObject { ["time"]=Stamp(0), ["value"]=SampleRow(row.Index,key) },false);
                var current=keys.FirstOrDefault(k=>Math.Round((Seconds(k!["time"]!)+row.Start)*Fps)==Frame);
                if (current!=null) current["value"]=value;
                else Put(keys,new System.Text.Json.Nodes.JsonObject { ["time"]=Stamp(local), ["value"]=value },false);
            }
        });
    }
    internal void RefreshSelection()=>Notify(nameof(Selection),nameof(LayerCount));
}

public sealed partial class Timeline
{
    internal string Search="";
    internal bool Magnetic=true;
    bool Matches(string name)=>name.Contains(Search,StringComparison.OrdinalIgnoreCase);

    internal double Snap(Editor vm,double shift)
    {
        double best=7*vm.Duration/Span,adjust=0;
        void Target(double time)
        {
            void Match(double edge)
            {
                double distance=time-edge-shift;
                if (Math.Abs(distance)<best) { best=Math.Abs(distance); adjust=distance; }
            }
            Match(anchor);
            if (drag=="Move") Match(vm.Rows[vm.Selection].End);
        }
        Target(vm.Frame/vm.Fps);
        Target(vm.LoopStart/vm.Fps);
        Target(vm.LoopEnd/vm.Fps);
        foreach (var time in vm.Markers()) Target(time);
        foreach (var row in vm.Rows)
        {
            if (row.Index==vm.Selection && drag=="Move") continue;
            if (row.Index!=vm.Selection || drag!="In") Target(row.Start);
            if (row.Index!=vm.Selection || drag!="Out") Target(row.End);
            foreach (var time in vm.Markers(vm.RowLayer(row.Index))) Target(time+row.Start);
            foreach (var time in row.Keys)
                if (drag!="Key" || !vm.Marked.Any(m=>m.Row==row.Index && Math.Abs(m.Time+row.Start-time)<1e-7))
                    Target(time);
        }
        return Math.Round((shift+adjust)*vm.Fps)/vm.Fps;
    }

    readonly LinkedList<int> recent=[];
    (long Version,int Epoch,uint Divider) generation;
    bool estimated;
    internal void Previewed(long version,int epoch,int frame,uint divider,uint budget,int bytes)
    {
        if (generation!=(version,epoch,divider)) recent.Clear();
        generation=(version,epoch,divider);
        int limit=bytes==0 ? 0 : (int)Math.Min(256,(budget&0x7fffffff)*1048576L/bytes);
        estimated=limit>0;
        recent.Remove(frame);
        recent.AddFirst(frame);
        while (recent.Count>(estimated?limit:256)) recent.RemoveLast();
        InvalidateVisual();
    }
    void DrawCoverage(DrawingContext dc,Editor vm)
    {
        if (vm.Version!=generation.Version || vm.Divider!=generation.Divider) return;
        foreach (int i in recent)
        {
            double x=At(i/vm.Fps/vm.Duration);
            if (x>=Left && x<Bounds.Width)
                dc.FillRectangle(estimated?Brushes.MediumSeaGreen:Brushes.SteelBlue,
                    new Rect(x,27,Math.Max(1,Span/vm.Fps/vm.Duration),3));
        }
    }
}
