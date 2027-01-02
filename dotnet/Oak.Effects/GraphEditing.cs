using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Text.Json.Nodes;
using static OakEffects.Editor;

namespace OakEffects;

public record NodeNote(string? Color=null,string? Comment=null,string? Group=null,int[]? EnabledEffects=null,bool Locked=false);

public sealed partial class Editor
{
    readonly Dictionary<string,Dictionary<string,NodeNote>> notes = [];
    internal string GraphScope
    {
        get
        {
            var node=doc["root"]!;
            string path=SceneKey;
            foreach (var entry in scope)
            {
                var layer=node["layers"]![entry.Index]!;
                path+="/"+NodeId(layer);
                node=layer["source"]!["comp"]!;
            }
            return path;
        }
    }
    string NoteKey(ulong id)=>GraphScope[SceneKey.Length..]+"/"+id;
    internal NodeNote Note(ulong id)=>notes.GetValueOrDefault(SceneKey)?.GetValueOrDefault(NoteKey(id)) ?? new();
    internal void Annotate(ulong[] ids,Func<NodeNote,NodeNote> update)
    {
        foreach (var id in ids) StoreNote(id,update(Note(id)));
        EnsureSaved();
        RebuildRows();
        Notify(nameof(Rows));
        Committed?.Invoke();
    }

    void StoreNote(ulong id,NodeNote note)
    {
        if (!notes.TryGetValue(SceneKey,out var data)) notes[SceneKey]=data=[];
        if (note==new NodeNote()) data.Remove(NoteKey(id));
        else data[NoteKey(id)]=note;
    }

    internal void Bypass(ulong[] ids)
    {
        var changed=new Dictionary<ulong,NodeNote>();
        EditCore(ls=>
        {
            foreach (var id in ids)
            {
                if (Node(ls,id)["effects"] is not JsonArray {Count:>0} stack) continue;
                var note=Note(id);
                var active=Enumerable.Range(0,stack.Count).Where(i=>stack[i]!["enabled"]?.GetValue<bool>()!=false).ToArray();
                if (active.Length==0 && note.EnabledEffects==null) continue;
                bool restoring=active.Length==0;
                foreach (var index in restoring ? note.EnabledEffects! : active)
                {
                    if (index<0 || index>=stack.Count) continue;
                    var fx=stack[index]!;
                    if (restoring && Descriptor(fx).Inputs.Contains("blend_in") && fx["sources"]?["blend_in"]==null) continue;
                    fx["enabled"]=restoring;
                }
                changed[id]=note with {EnabledEffects=restoring ? null : active};
            }
        },null,null,afterValidation:()=>
        {
            foreach (var (id,note) in changed) StoreNote(id,note);
        });
    }

    internal void PasteNodes(JsonObject[] originals)
    {
        if (originals.Length==0) return;
        var next=NextId;
        var ids=originals.ToDictionary(NodeId,_=>next++);
        Edit(ls=>
        {
            var ports=new Dictionary<ulong,ulong>();
            foreach (var original in originals)
            {
                var copy=original.DeepClone().AsObject();
                copy["id"]=ids[NodeId(original)];
                copy.Remove("graph_output");
                if (copy["parent"] is {} parent && ids.TryGetValue(parent.GetValue<ulong>(),out var parentId)) copy["parent"]=parentId;
                if (copy["matte"]!=null && (ls.Count==0 || !ids.ContainsValue(NodeId(ls[^1]!)))) copy.Remove("matte");
                if (MainInput(copy) is var src && ports.TryGetValue(src,out var port))
                    copy["source"]!["branch"]!["layer"]=port;
                foreach (var fx in copy["effects"]?.AsArray() ?? [])
                    if (fx!["sources"] is JsonObject inputs)
                        foreach (var (key,value) in inputs.ToArray())
                        {
                            ulong old=value!.GetValue<ulong>();
                            if (ports.TryGetValue(old,out var mapped) || ids.TryGetValue(old,out mapped)) inputs[key]=mapped;
                        }
                if (copy["graph_position"] is JsonArray pos)
                    copy["graph_position"]=new JsonArray(Scalar(pos[0])+32,Scalar(pos[1])+42);
                ls.Add((JsonNode)copy);
                if (PortId(original)!=0) ports[PortId(original)]=Publish(ls,copy);
            }
        },0);
        SelectOnly(0);
        SelectedNodes.UnionWith(ids.Values);
        Notify(nameof(Selection));
    }
}

public sealed partial class FlowCanvas
{
    JsonObject[] copied=[];
    string? copiedScope;
    void CopySelection()
    {
        if (picked.Count==0) return;
        copiedScope=Model.GraphScope;
        copied=Model.Layers.Where(l=>picked.Contains(NodeId(l!))).Select(l=>
        {
            var node=l!.DeepClone().AsObject();
            var c=sources[NodeId(l)];
            node["graph_position"]=new JsonArray(c.Origin.X,c.Origin.Y);
            int index=Model.Layers.IndexOf(l);
            if (index==0 || !picked.Contains(NodeId(Model.Layers[index-1]!))) node.Remove("matte");
            return node;
        }).ToArray();
    }
    void PasteSelection()
    {
        if (copiedScope==Model.GraphScope) Model.PasteNodes(copied);
        InvalidateVisual();
    }
    void ArrangeSelection(bool horizontal,bool distribute)
    {
        var selected=cards.Where(c=>picked.Contains(c.Id)).OrderBy(c=>horizontal?c.Origin.X:c.Origin.Y).ToArray();
        if (selected.Length<2) return;
        double Axis(Point p)=>horizontal?p.X:p.Y;
        double start=Axis(selected[0].Origin);
        double step=distribute?(Axis(selected[^1].Origin)-start)/(selected.Length-1):0;
        for (int i=0;i<selected.Length;i++)
        {
            var c=selected[i];
            c.Origin=horizontal?new(start+i*step,c.Origin.Y):new(c.Origin.X,start+i*step);
        }
        Save();
        InvalidateVisual();
    }

    void NodeMenu(Card? card)
    {
        var menu=new ContextMenu();
        void Add(string title,Action action,bool enabled=true)
        {
            var item=new MenuItem { Header=L.T(title),IsEnabled=enabled };
            item.Click+=(_,_)=>Run(action);
            menu.Items.Add(item);
        }
        Add("Paste nodes",PasteSelection,copiedScope==Model.GraphScope);
        if (card is {Id: not 0})
        {
            if (!picked.Contains(card.Id)) picked.Clear();
            picked.Add(card.Id);
            Select(card.Id);
            var ids=picked.ToArray();
            Add("Copy",CopySelection);
            Add("Duplicate",()=>{ CopySelection(); PasteSelection(); });
            Add("Bypass / enable",()=>Model.Bypass(ids));
            Add("Node properties…",()=>EditNote(card.Id));
            Add("Group nodes",()=>{
                var group=Guid.NewGuid().ToString("N");
                Model.Annotate(ids,n=>n with {Group=group});
            },ids.Length>1);
            Add("Ungroup nodes",()=>Model.Annotate(ids,n=>n with {Group=null}));
            Add("Align left edges",()=>ArrangeSelection(true,false),ids.Length>1);
            Add("Align top edges",()=>ArrangeSelection(false,false),ids.Length>1);
            Add("Distribute horizontally",()=>ArrangeSelection(true,true),ids.Length>2);
            Add("Distribute vertically",()=>ArrangeSelection(false,true),ids.Length>2);
            Add("Remove",()=>Model.RemoveNodes(ids));
        }
        menu.Open(this);
    }
    internal async void EditNote(ulong id)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var note=Model.Note(id);
        var scope=Model.GraphScope;
        var dialog=new NodeProperties();
        dialog.TitleBox.Text=sources[id].Title;
        dialog.Comment.Text=note.Comment;
        string?[] colors=[null,"#79CDAA","#80AEFF","#F9AC5E","#EA86B4","#C29CFF"];
        dialog.TagColor.ItemsSource=colors.Select(v=>v==null ? L.T("Automatic label") : "■ "+v).ToArray();
        dialog.TagColor.SelectedIndex=Math.Max(0,Array.IndexOf(colors,note.Color));
        if (!await dialog.ShowDialog<bool>(owner) || Model.GraphScope!=scope || !sources.ContainsKey(id)) return;
        Run(()=>
        {
            var name=dialog.TitleBox.Text?.Trim();
            if (!string.IsNullOrEmpty(name) && name!=sources[id].Title) Model.Edit(ls=>Node(ls,id)["name"]=name);
            Model.Annotate([id],n=>n with {Comment=dialog.Comment.Text, Color=colors[dialog.TagColor.SelectedIndex]});
        });
    }
}

public sealed partial class NodeProperties : Window
{
    public NodeProperties()
    {
        InitializeComponent();
        Apply.Click+=(_,_)=>Close(true);
        Cancel.Click+=(_,_)=>Close(false);
    }
}
