using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Globalization;
using System.Text.Json.Nodes;
using static OakEffects.Editor;

namespace OakEffects;

public sealed class FlowCanvas : Control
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
    readonly HashSet<ulong> picked = [];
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
    bool selecting;
    string scope = "";

    internal void Attach(EffectsView owner)
    {
        view = owner;
        SizeChanged += (_,_) =>
        {
            if (cards.Count != 0 && gesture == Gesture.Idle && Model.OutputPosition == null) PlaceOutput();
        };
        Model.PropertyChanged += (_,e) =>
        {
            if (e.PropertyName == nameof(Editor.Rows)) Build();
            if (e.PropertyName == nameof(Editor.Selection) && !selecting)
            {
                picked.Clear();
                if (Active != 0) picked.Add(Active);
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
        for (int i=0;i<ls.Count;i++)
        {
            var layer = ls[i]!;
            var row = Model.Rows[ls.Count-1-i];
            var card = new Card(NodeId(layer),row.Name,row.Color);
            if (!reset && layer["graph_position"] is JsonArray p)
                saved[card.Id] = new(p[0]!.GetValue<double>(),p[1]!.GetValue<double>());
            cards.Add(card);
            sources[card.Id] = card;
            if (PortId(layer) != 0) sources[PortId(layer)] = card;
            if (IsBranch(layer)) card.Inputs.Add(new(MainInput(layer),-1,"",L.T("Image input"),Green));
            if (layer["effects"] is JsonArray effects)
            {
                for (int n=0;n<effects.Count;n++)
                {
                    var fx = effects[n]!;
                    var name = fx["type_id"]!.ToString().Replace("org.olivevideoeditor.Olive.","");
                    card.Stack.Add((fx["enabled"]?.GetValue<bool>() == false ? "○ " : "● ")+Model.EffectName(
                        Model.Effects.FirstOrDefault(x => x.Equals(name,StringComparison.OrdinalIgnoreCase)) ?? name));
                    foreach (var key in Ports(fx))
                    {
                        string label = key switch { "blend_in"=>"Foreground input","core_in"=>"Core matte",
                            "garbage_in"=>"Garbage matte",_=>"Mask input" };
                        card.Inputs.Add(new(fx["sources"]?[key]?.GetValue<ulong>() ?? 0,n,key,
                            (effects.Count>1 ? $"{n+1} · " : "")+L.T(label),key=="blend_in" ? Amber : Blue));
                    }
                }
            }
            if (layer["matte"] != null && i>0) card.Inputs.Add(new(NodeId(ls[i-1]!),-2,"",L.T("Mask input"),Blue));
            if (!Routed(layer) && (i+1 == ls.Count || ls[i+1]!["matte"] == null)
                && layer["enabled"]?.GetValue<bool>() != false && layer["source"]?.ToString() != "null"
                && (layer["source"] as JsonObject)?["audio"] == null)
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
        var next = Model.SceneKey + "/" + Model.Breadcrumb;
        if (next != scope || !sources.ContainsKey(view.Solo) && view.Solo != 0)
        {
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

    internal void Add(string? effect,Point? screen=null) => Run(() =>
    {
        if (screen is Point drop && cards.LastOrDefault(c => c.Id != 0 && c.Bounds.Contains(World(drop))) is {} target)
        {
            if (effect is not ("Merge" or "KeyMix")) Select(target.Id);
            screen = null;
        }
        if (Active == 0) throw new InvalidOperationException(L.T("Choose a visual source"));
        bool merge = effect is "Merge" or "KeyMix";
        if (merge && picked.Count != 2) throw new InvalidOperationException(L.T("Select two images to merge"));
        var from = merge ? picked.First(id => id != Active) : Active;
        Model.Branch(from,effect,merge ? Active : 0,screen is Point p ? World(p) : null);
    });
    internal void ToggleOutput() => Run(() =>
    {
        if (Model.Selected is {} l) Model.SendToOutput(Active,Routed(l));
    });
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
        if (gesture==Gesture.Wire && sources.TryGetValue(wire,out var source))
            NodeBoard.Wire(dc,source.Output,cursor,Brushes.White);
        if (gesture==Gesture.Box) dc.DrawRectangle(null,new Pen(Green),Box);
    }
    void Select(ulong id)
    {
        selecting = true;
        try { Model.Selection = Model.Layers.Count-1-Model.Layers.IndexOf(Node(Model.Layers,id)); }
        finally { selecting = false; }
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
            return;
        }
        else if (card == null)
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) picked.Clear();
            gesture=Gesture.Box;
        }
        else if (card.Id == 0) { outputAnchor=card.Origin; gesture=Gesture.Output; }
        else if (Near(card.Output,cursor)) { gesture=Gesture.Wire; wire=card.Id; }
        else
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && picked.Remove(card.Id))
            {
                if (picked.Count>0) Select(picked.Last());
                InvalidateVisual();
                return;
            }
            if (!picked.Contains(card.Id) && !e.KeyModifiers.HasFlag(KeyModifiers.Control)) picked.Clear();
            picked.Add(card.Id);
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
        e.Pointer.Capture(this);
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
            if (picked.Count>0) Select(picked.Last());
        }
        if (mode==Gesture.Wire) Run(() =>
        {
            if (cards[^1].Bounds.Inflate(10).Contains(cursor)) Model.SendToOutput(wire,true);
            else if (Hit(cursor) is {} hit)
            {
                if (hit.Pin.Effect!=-2) Model.Route(wire,hit.Card.Id,hit.Pin.Effect,hit.Pin.Key);
            }
            else if (!Near(cursor,start) && !cards.Any(c=>c.Bounds.Contains(cursor)))
                Model.Branch(wire,position:cursor);
        });
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (gesture==Gesture.Idle) return;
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
        switch (e.Key)
        {
            case Key.Space when e.KeyModifiers == KeyModifiers.Control: SearchEffects?.Invoke(); break;
            case Key.D1: Preview(true); break;
            case Key.D2: Preview(false); break;
            case Key.F: Fit(); break;
            case Key.Delete when picked.Count>0: Run(()=>Model.RemoveNodes(picked.ToArray())); break;
            default: return;
        }
        e.Handled=true;
    }
}
