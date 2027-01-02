using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Globalization;
using System.Text.Json.Nodes;
using static OakEffects.Editor;

namespace OakEffects;

public sealed partial class FlowCanvas : Control
{
    const int WidthPx = 172;
    record Socket(ulong Source,int Effect,string Key,string Label,IBrush Ink);
    sealed class Card(ulong id,string title,IBrush color)
    {
        public ulong Id = id;
        public string Title = title;
        public IBrush Color = color;
        public Point Origin;
        public int Depth;
        public List<Socket> Inputs = [];
        public List<string> Stack = [];
        public Rect Bounds => new(Origin,new Size(WidthPx,36+21*(Inputs.Count+Stack.Count)));
        public Point Output => Origin + new Point(WidthPx,16);
        public Point Pin(int i) => Origin + new Point(0,39+21*i);
    }

    static readonly IBrush Back = Brush.Parse("#141918"), Face = Brush.Parse("#28322f"),
        Green = Brush.Parse("#77d3ad"), Blue = Brush.Parse("#80bef2"), Amber = Brush.Parse("#ffbd6d");
    readonly List<Card> cards = [];
    readonly Dictionary<ulong,Card> sources = [];
    HashSet<ulong> picked => Model.SelectedNodes;
    EffectsView view = null!;
    Editor Model => view.Model;
    ulong Active => Model.Selected is {} layer ? NodeId(layer) : 0;
    internal Action<bool>? PreviewChanged;
    internal Action? SearchEffects;
    double zoom = 1;
    Point offset = new(30,20), start, cursor, last;
    enum Gesture { Idle, Move, Output, Pan, Wire, Box }
    Point press, outputAnchor;
    bool moved;
    bool manualViewport;
    readonly Dictionary<ulong,Point> anchors = [];
    internal Point OutputScreen => offset + new Point(cards[^1].Origin.X*zoom,cards[^1].Origin.Y*zoom);

    // Keep the sink beyond every source, even in a wide, sparsely populated graph.
    void PlaceOutput()
    {
        var output = cards[^1];
        double right = cards.Take(cards.Count-1).Select(c => c.Bounds.Right+124).DefaultIfEmpty(0).Max();
        if (!manualViewport && Bounds.Width > 100)
            zoom = Math.Clamp((Bounds.Width-32-offset.X)/(right+WidthPx),.1,1);
        output.Origin = new(Math.Max(right,(Bounds.Width-32-offset.X)/zoom-WidthPx),
            Math.Max(0,(Bounds.Height/2-offset.Y)/zoom-output.Bounds.Height/2));
        InvalidateVisual();
    }
    Gesture gesture;
    ulong wire;
    ulong[] prior = [];
    string scope = "";

    internal void Attach(EffectsView owner)
    {
        view = owner;
        view.EditNodeNote=EditNote;
        SizeChanged += (_,_) =>
        {
            if (cards.Count != 0 && gesture == Gesture.Idle && Model.OutputPosition == null) PlaceOutput();
        };
        Model.PropertyChanged += (_,e) =>
        {
            if (e.PropertyName == nameof(Editor.Rows)) Build();
            if (e.PropertyName == nameof(Editor.Selection))
            {
                if (view.Comparing) Compare(Active!=0);
                InvalidateVisual();
            }
        };
        Build();
    }

    void Build(bool reset = false)
    {
        cards.Clear();
        sources.Clear();
        var ls = Model.Layers;
        var saved = new Dictionary<ulong,Point>();
        var output = new Card(0,L.T("Output"),Green);
        foreach (var pass in Model.RenderPlan.Passes)
        {
            int i = pass.Layer;
            var layer = ls[i]!;
            var row = Model.Rows[ls.Count-1-i];
            var note=Model.Note(NodeId(layer));
            var color=note.Color!=null && Color.TryParse(note.Color,out var tag) ? new SolidColorBrush(tag) : row.Color;
            var card = new Card(NodeId(layer),row.Name,color);
            if (!reset && layer["graph_position"] is JsonArray p)
                saved[card.Id] = new(p[0]!.GetValue<double>(),p[1]!.GetValue<double>());
            if (!string.IsNullOrWhiteSpace(note.Comment)) card.Stack.Add("✎ "+note.Comment);
            cards.Add(card);
            sources[card.Id] = card;
            if (pass.Port != 0) sources[pass.Port] = card;
            if (layer["effects"] is JsonArray effects)
            {
                for (int n=0;n<effects.Count;n++)
                {
                    var fx = effects[n]!;
                    var name = fx["type_id"]!.ToString().Replace("org.olivevideoeditor.Olive.","");
                    card.Stack.Add((fx["enabled"]?.GetValue<bool>() == false ? "○ " : "● ")+Model.EffectName(
                        Model.Effects.FirstOrDefault(x => x.Equals(name,StringComparison.OrdinalIgnoreCase)) ?? name));
                }
            }
            foreach (var input in pass.Inputs)
            {
                var label = input.Key switch { "blend_in"=>"Foreground input","core_in"=>"Core matte",
                    "garbage_in"=>"Garbage matte",_ when input.Effect == -1 => "Image input",_=>"Mask input" };
                var prefix = input.Effect >= 0 && card.Stack.Count>1 ? $"{input.Effect+1} · " : "";
                card.Inputs.Add(new(input.Source,input.Effect,input.Key,prefix+L.T(label),
                    input.Effect == -1 ? Green : input.Key == "blend_in" ? Amber : Blue));
            }
            if (pass.Output)
                output.Inputs.Insert(0,new(card.Id,-2,"",row.Name,row.Color));
        }
        cards.Add(output);
        var heights = new Dictionary<int,double>();

        foreach (var c in cards)
        {
            foreach (var pin in c.Inputs)
                if (sources.TryGetValue(pin.Source,out var input)) c.Depth = Math.Max(c.Depth,input.Depth+1);
            c.Origin = new(c.Depth*258,heights.GetValueOrDefault(c.Depth));
            if (saved.TryGetValue(c.Id,out var point)) c.Origin = point;
            heights[c.Depth] = Math.Max(heights.GetValueOrDefault(c.Depth),c.Bounds.Bottom+28);

        }
        var next = Model.GraphScope;
        if (next != scope || !sources.ContainsKey(view.Solo) && view.Solo != 0)
        {
            if (scope != next) picked.Clear();
            scope = next;
            manualViewport = false;
            Preview(false);
            offset = new(30,20);
            zoom = 1;
        }
        if (!reset && Model.OutputPosition is Point outputPoint) output.Origin = outputPoint;
        else PlaceOutput();
        picked.RemoveWhere(id => !sources.ContainsKey(id));
        if (Active != 0) picked.Add(Active);
        InvalidateVisual();
    }

    void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Model.Status = ex.Message; Build(); }
    }

    internal void DropEffect(string effect,Point screen) => Run(() =>
    {
        var point = World(screen);
        if (cards.LastOrDefault(c => c.Bounds.Contains(point)) is {} target)
        {
            if (target.Id == 0) return;
            picked.Clear();
            picked.Add(target.Id);
            Select(target.Id);
            view.ApplyLibraryEffect(effect);
            return;
        }
        var hitPen = new Pen(Brushes.White,12/zoom);
        foreach (var card in cards)
            for (int n=0;n<card.Inputs.Count;n++)
            {
                var input = card.Inputs[n];
                if (!sources.TryGetValue(input.Source,out var src) ||
                    !NodeBoard.WirePath(src.Output,card.Pin(n)).StrokeContains(hitPen,point)) continue;
                if (card.Id == 0 || input.Effect != -2)
                    Model.InsertFilter(effect,point,src.Id,card.Id,input.Effect,input.Key);
                return;
            }
        Model.InsertFilter(effect,point);
    });

    internal void Add(string? effect) => Run(() =>
    {
        if (Active == 0) throw new InvalidOperationException(L.T("Choose a visual source"));
        bool merge = effect is "Merge" or "KeyMix";
        if (merge && picked.Count != 2) throw new InvalidOperationException(L.T("Select two images to merge"));
        var from = merge ? picked.First(id => id != Active) : Active;
        Model.Branch(from,effect,merge ? Active : 0);
    });
    internal void ToggleOutput() => Run(() =>
    {
        if (Model.Selected is {} l) Model.SendToOutput(Active,Routed(l));
    });
    internal void Compare(bool on)
    {
        view.PreviewGraph(on ? Active : 0,on && Active!=0);
        PreviewChanged?.Invoke(view.Solo!=0);
        InvalidateVisual();
    }
    internal void Preview(bool on)
    {
        view.PreviewGraph(on ? Active : 0);
        PreviewChanged?.Invoke(view.Solo != 0);
        InvalidateVisual();
    }
    void Save(bool reset = false) => Run(() => Model.GraphLayout(cards.Where(c => c.Id != 0).ToDictionary(c => c.Id,c => c.Origin),reset:reset));
    internal void ArrangeNodes() { manualViewport=false; zoom=1; offset=new(30,20); Build(true); Save(true); Fit(); }
    internal void Fit()
    {
        manualViewport=true;
        var area = cards.Select(c => c.Bounds).Aggregate((a,b) => a.Union(b));
        zoom = Math.Clamp(Math.Min((Bounds.Width-44)/area.Width,(Bounds.Height-44)/area.Height),.1,1.5);
        offset = new(Bounds.Width/2-area.Center.X*zoom,Bounds.Height/2-area.Center.Y*zoom);
        InvalidateVisual();
    }
    Point World(Point p) => new((p.X-offset.X)/zoom,(p.Y-offset.Y)/zoom);
    static bool Near(Point a,Point b) => Math.Abs(a.X-b.X)<10 && Math.Abs(a.Y-b.Y)<10;
    Rect Box => new Rect(start,cursor).Normalize();
    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Back,new Rect(Bounds.Size));
        using var transform = dc.PushTransform(Matrix.CreateScale(zoom,zoom)*Matrix.CreateTranslation(offset.X,offset.Y));
        foreach (var group in cards.Where(c=>c.Id!=0).GroupBy(c=>Model.Note(c.Id).Group))
            if (group.Key!=null)
                dc.DrawRectangle(Brush.Parse("#1826A889"),new Pen(Green),group.Select(c=>c.Bounds).Aggregate((a,b)=>a.Union(b)).Inflate(12),8,8);
        foreach (var c in cards)
            for (int i=0;i<c.Inputs.Count;i++)
                if (sources.TryGetValue(c.Inputs[i].Source,out var src))
                    NodeBoard.Wire(dc,src.Output,c.Pin(i),c.Inputs[i].Ink);
        foreach (var c in cards)
        {
            var ink = picked.Contains(c.Id) ? Green : c.Color;
            dc.DrawRectangle(Face,new Pen(ink,picked.Contains(c.Id)?2:1),c.Bounds,6,6);
            void Text(string s,double y,IBrush brush)
            {
                var label = new FormattedText(s,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                    Typeface.Default,13,brush){ MaxTextWidth=WidthPx-24,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis };
                dc.DrawText(label,c.Origin+new Point(12,y));
            }
            Text((c.Id==view.Solo ? "◉ " : "")+c.Title,6,ink);
            if (c.Id!=0) dc.DrawEllipse(Green,null,c.Output,6,6);
            for (int i=0;i<c.Inputs.Count;i++)
            {
                var pin=c.Inputs[i];
                dc.DrawEllipse(pin.Source==0 ? Back : pin.Ink,new Pen(pin.Ink,2),c.Pin(i),5,5);
                Text(pin.Label,30+i*21,Brushes.White);
            }
            for (int i=0;i<c.Stack.Count;i++) Text(c.Stack[i],30+(i+c.Inputs.Count)*21,Green);
        }
        if (gesture==Gesture.Wire && destination!=null) NodeBoard.Wire(dc,cursor,start,Brushes.White);
        if (gesture==Gesture.Wire && sources.TryGetValue(wire,out var source))
            NodeBoard.Wire(dc,source.Output,cursor,Brushes.White);
        if (gesture==Gesture.Box) dc.DrawRectangle(null,new Pen(Green),Box);
    }
    (ulong Id,Socket Pin)? destination;
    void Select(ulong id)
    {
        var group = picked.ToArray();
        Model.Selection = Model.Layers.Count-1-Model.Layers.IndexOf(Node(Model.Layers,id));
        picked.UnionWith(group);
        view.SyncLayers();
    }

    (Card Card,Socket Pin)? Hit(Point p)
    {
        foreach (var card in cards)
            for (int i=0;i<card.Inputs.Count;i++)
                if (Near(p,card.Pin(i))) return (card,card.Inputs[i]);
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        destination=null;
        prior = picked.ToArray();
        press=last=e.GetPosition(this);
        moved=false;
        start=cursor=World(last);
        var buttons=e.GetCurrentPoint(this).Properties;
        var card=cards.LastOrDefault(c=>c.Bounds.Inflate(8).Contains(cursor));
        e.Handled=true;
        if (buttons.IsMiddleButtonPressed) gesture=Gesture.Pan;
        else if (buttons.IsRightButtonPressed)
        {
            if (Hit(cursor) is {} hit) Run(() =>
            {
                if (hit.Card.Id==0) Model.SendToOutput(hit.Pin.Source,false);
                else if (hit.Pin.Effect!=-2) Model.Route(0,hit.Card.Id,hit.Pin.Effect,hit.Pin.Key);
            });
            else NodeMenu(card);
            return;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && Hit(cursor) is {} pin && pin.Card.Id!=0 && pin.Pin.Effect!=-2)
        {
            destination=(pin.Card.Id,pin.Pin);
            gesture=Gesture.Wire;
            wire=0;
        }
        else if (card == null)
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) picked.Clear();
            gesture=Gesture.Box;
        }
        else if (card.Id == 0) { outputAnchor=card.Origin; gesture=Gesture.Output; }
        else if (Near(card.Output,cursor) || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { gesture=Gesture.Wire; wire=card.Id; }
        else
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && picked.Remove(card.Id))
            {
                if (picked.Count>0) Select(picked.Last()); else Model.ClearLayerSelection();
                InvalidateVisual();
                return;
            }
            if (!picked.Contains(card.Id) && !e.KeyModifiers.HasFlag(KeyModifiers.Control)) picked.Clear();
            picked.Add(card.Id);
            if (Model.Note(card.Id).Group is {} group && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
                picked.UnionWith(cards.Where(c=>c.Id!=0 && Model.Note(c.Id).Group==group).Select(c=>c.Id));
            Select(card.Id);
            if (e.ClickCount==2)
            {
                if (Model.IsComp) Run(Model.EnterComp);
                else view.RevealInspector?.Invoke();
                return;
            }
            anchors.Clear();
            foreach (var c in cards.Where(c=>picked.Contains(c.Id))) anchors[c.Id]=c.Origin;
            gesture=Gesture.Move;
        }
        GestureCapture.Start(this,e.Pointer);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (gesture==Gesture.Idle) return;
        Drag(e.GetPosition(this));
    }

    void Drag(Point screen)
    {
        var delta=screen-last;
        last=screen;
        if (gesture==Gesture.Pan) { manualViewport=true; offset+=delta; }
        cursor=World(screen);
        moved |= GraphMotion.Started(press,screen);
        if (moved && gesture==Gesture.Output)
            cards[^1].Origin=GraphMotion.Position(outputAnchor,press,screen,zoom);
        if (moved && gesture==Gesture.Move)
            foreach (var c in cards)
                if (anchors.TryGetValue(c.Id,out var anchor)) c.Origin=GraphMotion.Position(anchor,press,screen,zoom);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (gesture==Gesture.Idle) return;
        Drag(e.GetPosition(this));
        var mode=gesture;
        gesture=Gesture.Idle;
        e.Pointer.Capture(null);
        if (mode==Gesture.Output)
        {
            if (moved) Run(()=>Model.GraphLayout(new Dictionary<ulong,Point>(),cards[^1].Origin));
            else Preview(false);
        }
        if (mode==Gesture.Move && moved) Save();
        if (mode==Gesture.Box)
        {
            foreach (var c in cards.Where(c=>c.Id!=0 && Box.Intersects(c.Bounds))) picked.Add(c.Id);
            if (picked.Count>0) Select(picked.Last()); else Model.ClearLayerSelection();
        }
        if (mode==Gesture.Wire) Run(() =>
        {
            if (destination is {} target)
            {
                var src=cards.LastOrDefault(c=>c.Id!=0 && c.Bounds.Inflate(8).Contains(cursor));
                if (src!=null && src.Id!=target.Id) Model.Route(src.Id,target.Id,target.Pin.Effect,target.Pin.Key);
            }
            else if (cards[^1].Bounds.Inflate(10).Contains(cursor)) Model.SendToOutput(wire,true);
            else if (Hit(cursor) is {} hit)
            {
                if (hit.Pin.Effect!=-2) Model.Route(wire,hit.Card.Id,hit.Pin.Effect,hit.Pin.Key);
            }
        });
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (gesture==Gesture.Idle) return;
        if (gesture == Gesture.Box)
        {
            picked.Clear();
            picked.UnionWith(prior);
        }
        gesture=Gesture.Idle;
        Build();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var p=e.GetPosition(this);
        manualViewport=true;
        var pos=World(p);
        zoom=Math.Clamp(zoom*Math.Pow(1.15,e.Delta.Y),.1,3);
        offset=new(p.X-pos.X*zoom,p.Y-pos.Y*zoom);
        InvalidateVisual();
        e.Handled=true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool command=e.KeyModifiers==(OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Space when e.KeyModifiers == KeyModifiers.Control: SearchEffects?.Invoke(); break;
            case Key.C when command: CopySelection(); break;
            case Key.V when command: Run(PasteSelection); break;
            case Key.D when command:
                if (picked.Count>0) Run(()=>{CopySelection(); PasteSelection();});
                break;
            case Key.F2 when Active!=0: EditNote(Active); break;
            case Key.D1: Preview(true); break;
            case Key.D2: Preview(false); break;
            case Key.F: Fit(); break;
            case Key.Delete or Key.Back when picked.Count>0: Run(()=>Model.RemoveNodes(picked.ToArray())); break;
            default: return;
        }
        e.Handled=true;
    }
}
