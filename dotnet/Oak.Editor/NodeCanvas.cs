using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using Quercus;

internal sealed partial class Workspace
{
    private readonly Dictionary<(ulong Clip, ulong Node), Point> nodePositions = [];
    private sealed record GraphGesture(IPointer Pointer, Point Start, EffectGraph View, ulong Id, Point Anchor,
        Action? Click, bool Wiring);
    private GraphGesture? gesture;
    private readonly Line dragWire = new() { Stroke = Panels.Text, StrokeThickness = 2, IsHitTestVisible = false };
    private bool graphMoved;

    /// <summary>Attach node movement or port wiring to a graph handle.</summary>
    private void GraphHandle(Control handle, EffectGraph view, ulong id, Point anchor, bool wiring, Action? click = null)
    {
        handle.Cursor = new Cursor(wiring ? StandardCursorType.Cross : StandardCursorType.SizeAll);
        handle.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed || gesture != null) return;
            gesture = new(e.Pointer, e.GetPosition(nodeCanvas), view, id, anchor, click, wiring);
            graphMoved = false;
            e.Pointer.Capture(nodeCanvas);
            nodeCanvas.Focus();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Repaint the graph after a layout or connection change.</summary>
    private void RedrawGraph(EffectGraph view)
    {
        nodeCanvas.Children.Clear();
        nodeCanvas.Width = 800;
        nodeCanvas.Height = 240;
        outputButton = null;
        outputNode = null;
        DrawGraph(view, view.Nodes.ToDictionary(n => n.Id));
    }

    /// <summary>Release unfinished wiring and movement state.</summary>
    private bool CancelGraphGesture()
    {
        if (gesture is not { } g) return false;
        gesture = null;
        nodeCanvas.Children.Remove(dragWire);
        if (g.Pointer.Captured == nodeCanvas) g.Pointer.Capture(null);
        if (graphMoved && !g.Wiring && graph == g.View)
        {
            nodePositions[(g.View.Clip, g.Id)] = g.Anchor;
            RedrawGraph(g.View);
        }
        return true;
    }

    /// <summary>Install graph pointer and cancellation handlers.</summary>
    private void InitializeGraphGestures()
    {
        nodeCanvas.Focusable = true;
        nodeCanvas.PointerCaptureLost += (_, e) =>
        {
            if (gesture?.Pointer == e.Pointer) CancelGraphGesture();
        };
        nodeCanvas.PointerMoved += (_, e) =>
        {
            if (gesture is not { } g || g.Pointer != e.Pointer || graph != g.View) return;
            var p = e.GetPosition(nodeCanvas);
            if (!graphMoved && !OakEffects.GraphMotion.Started(g.Start,p)) return;
            graphMoved = true;
            if (g.Wiring)
            {
                dragWire.StartPoint = g.Anchor;
                dragWire.EndPoint = p;
                if (!nodeCanvas.Children.Contains(dragWire)) nodeCanvas.Children.Add(dragWire);
            }
            else
            {
                var location = OakEffects.GraphMotion.Position(g.Anchor,g.Start,p);
                nodePositions[(g.View.Clip, g.Id)] = new(Math.Max(18, location.X), Math.Max(50, location.Y));
                RedrawGraph(g.View);
            }
            e.Handled = true;
        };
        nodeCanvas.PointerReleased += (_, e) =>
        {
            if (gesture is not { } g || g.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            var point = e.GetPosition(nodeCanvas);
            gesture = null;
            nodeCanvas.Children.Remove(dragWire);
            e.Pointer.Capture(null);
            e.Handled = true;
            if (graph != g.View) return;
            if (!graphMoved) { if (g.Click != null) Try(g.Click); return; }
            if (!g.Wiring || nodeCanvas.InputHitTest(point) is not Visual hit) return;
            var input = hit.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault();
            if (input?.Tag is ValueTuple<ulong, string> port && input.IsEnabled)
                Try(() => Change(() => document.Connect(g.View, g.Id, port.Item1, port.Item2)));
        };
    }

    /// <summary>Lay out editable nodes and their connections.</summary>
    private void DrawGraph(EffectGraph view, Dictionary<ulong, GraphNode> nodes)
    {
        const double stride = 310, width = 210;
        var output = new Dictionary<ulong, Point>();
        var inputs = new Dictionary<(ulong, string), Point>();
        var order = view.Chain.Append(view.Clip).Concat(view.Nodes.Select(n => n.Id)).Distinct().ToArray();
        nodeCanvas.Width = Math.Max(nodeCanvas.Width, stride * order.Length + 24);
        // Position an element in canvas coordinates.
        void Place(Control c, double x, double y)
        {
            Canvas.SetLeft(c, x);
            Canvas.SetTop(c, y);
            nodeCanvas.Children.Add(c);
        }
        // Insert a mixer into the current graph.
        void AddMixer(string label, string type, double x)
        {
            var add = ActionButton("+ " + label, () => Change(() => document.AddMixNode(view, type)));
            add.Tag = type;
            add.IsEnabled = !view.Locked;
            Place(add, x, 8);
        }
        AddMixer(Labels.Dissolve, EditorSession.Dissolve, 16);
        AddMixer(Labels.KeyMix, EditorSession.KeyMix, 128);
        Place(new TextBlock { Text = Labels.ConnectHint }, 254, 14);
        for (int i = 0; i < order.Length; i++)
        {
            var node = nodes[order[i]];
            var location = nodePositions.GetValueOrDefault((view.Clip, node.Id), new Point(i * stride + 24, 58));
            double x = location.X, top = location.Y;
            nodeCanvas.Width = Math.Max(nodeCanvas.Width, x + width + 48);
            var ports = node.Inputs.Where(p => p.Connectable).ToArray();
            bool title = titleMotion?.Node == node.Id;
            double height = 92 + ports.Length * 32 + (title ? 44 : 0);
            nodeCanvas.Height = Math.Max(nodeCanvas.Height, top + height + 75);
            var body = new Border
            {
                Background = Panels.NodeCard, BorderBrush = node.Enabled ? Panels.Accent : Brushes.Gray,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Width = width, Height = height
            };
            GraphHandle(body, view, node.Id, location, false);
            Place(body, x, top);
            var tint = node.Id == view.Clip ? Panels.NodeClip :
                view.OffStack.Contains(node.Id) ? Panels.NodeOff : Panels.NodeEffect;
            Place(new Border { Background = tint, Width = width - 2, Height = 30,
                CornerRadius = new CornerRadius(4, 4, 0, 0), IsHitTestVisible = false }, x + 1, top + 1);
            string label = node.Id == view.Clip ? Labels.Translate("node.category.output", Local("输出", "Output"))
                : node.Role == GraphRole.Effect ? Labels.EffectName(node.Type, node.Label) : node.Label;
            var name = new TextBlock { Text = label, Tag = ("node-title", node.Id), Foreground = Panels.Text, Width = width - 28,
                TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(name, node.Type);
            if (parameterTargets.ContainsKey(node.Id))
            {
                var jump = ActionButton(label + "  ↗", () => JumpToParameters(node.Id), Labels.EditParameters);
                jump.Background = Brushes.Transparent;
                jump.Tag = ("parameters", node.Id);
                jump.MaxWidth = width - 16;
                jump.Height = 26;
                jump.Padding = new Thickness(4, 0);
                GraphHandle(jump, view, node.Id, location, false, () => JumpToParameters(node.Id));
                Place(jump, x + 8, top + 4);
            }
            else
            {
                GraphHandle(name, view, node.Id, location, false);
                Place(name, x + 14, top + 10);
            }
            if (node.HasOutput && node.Id != view.Clip)
            {
                var port = new Button { Content = "▶", Width = 32, Height = 28,
                    Padding = new Thickness(5), IsEnabled = !view.Locked };
                port.Tag = node.Id;
                ToolTip.SetTip(port, Labels.OutputPort);
                port.Click += (_, _) =>
                {
                    if (outputButton != null) outputButton.ClearValue(BackgroundProperty);
                    outputNode = outputNode == node.Id ? null : node.Id;
                    outputButton = outputNode == null ? null : port;
                    if (outputButton != null) port.Background = Panels.Accent;
                };
                output[node.Id] = new(x + width, top + 48);
                GraphHandle(port, view, node.Id, output[node.Id], true,
                    () => port.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                Place(port, x + width - 32, top + 34);
            }
            for (int j = 0; j < ports.Length; j++)
            {
                var socket = ports[j];
                double y = top + 34 + j * 32;
                var port = ActionButton("◀ " + (node.Id == view.Clip && socket.Id == "texin"
                    ? Labels.Translate("node.category.input", Local("输入", "Input"))
                    : Labels.ParameterName(node.Type, socket.Id, socket.Label)), () =>
                {
                    if (outputNode is not ulong from) throw new InvalidOperationException(Labels.ConnectHint);
                    Change(() => document.Connect(view, from, node.Id, socket.Id));
                }, Labels.InputPort);
                port.Tag = (node.Id, socket.Id);
                port.IsEnabled = !view.Locked;
                port.MaxWidth = width - 45;
                port.Height = 28;
                port.Padding = new Thickness(5, 2);
                inputs[(node.Id, socket.Id)] = new(x, y + 14);
                Place(port, x, y);
            }
            if (title)
                Place(TitleMotionPicker(view, width - 20), x + 10, top + 68 + ports.Length * 32);
            if (view.Effects.Contains(node.Id) || (node.CanStack && view.OffStack.Contains(node.Id)))
                Place(EffectActions(view, node), x + 10, top + height - 40);
            else if (node.Type is EditorSession.Dissolve or EditorSession.KeyMix && view.OffStack.Contains(node.Id))
                Place(RemoveMixer(view, node), x + 10, top + height - 40);
        }
        int routed = 0;
        foreach (var edge in view.Edges)
        {
            if (!output.TryGetValue(edge.From, out var a) || !inputs.TryGetValue((edge.To, edge.Input), out var b))
                continue;
            // Route a connection between the selected ports.
            void Wire(Point start, Point end)
            {
                var line = new Line { StartPoint = start, EndPoint = end, Stroke = Panels.Accent,
                    StrokeThickness = 2, IsHitTestVisible = false };
                nodeCanvas.Children.Insert(0, line);
            }
            Point middle;
            if (b.X > a.X && b.X - a.X < stride)
            {
                var segment = new BezierSegment
                {
                    Point1 = new Point(a.X + (b.X - a.X) * .55, a.Y),
                    Point2 = new Point(b.X - (b.X - a.X) * .55, b.Y), Point3 = b
                };
                var figure = new PathFigure { StartPoint = a, IsClosed = false, Segments = new() { segment } };
                nodeCanvas.Children.Insert(0, new Avalonia.Controls.Shapes.Path
                {
                    Data = new PathGeometry { Figures = new() { figure } },
                    Stroke = Panels.Accent, StrokeThickness = 2, IsHitTestVisible = false
                });
                middle = new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            }
            else
            {
                double y = nodeCanvas.Height - 40 + 36 * routed++;
                Point from = new(a.X + 18, a.Y), to = new(b.X - 18, b.Y);
                Point start = new(from.X, y), end = new(to.X, y);
                Wire(a, from);
                Wire(from, start);
                Wire(start, end);
                Wire(end, to);
                Wire(to, b);
                middle = new((start.X + end.X) / 2, y);
            }
            var cut = ActionButton("×", () => Change(() => document.Disconnect(view, edge)), Labels.Disconnect);
            cut.Tag = edge;
            cut.IsEnabled = !view.Locked && !edge.Synthetic && edge.Element == -1;
            cut.Width = cut.Height = 26;
            cut.Padding = new Thickness(7, 1);
            Place(cut, middle.X - 13, middle.Y - 13);
        }
        nodeCanvas.Height += routed * 36;
    }
}
