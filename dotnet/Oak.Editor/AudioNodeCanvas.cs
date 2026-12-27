using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private const int AudioSourceNode = -1;
    private const int AudioOutputNode = -2;
    private const double AudioNodeWidth = 210;
    private const double AudioNodeStride = 250;
    private readonly Dictionary<(ulong Clip, int Node), Point> audioNodePositions = [];
    private (ulong Clip, int Node)? audioSelection;

    /// <summary>Build the audio signal path for the selected clip.</summary>
    private void DrawAudioNodeCanvas(AudioChain chain)
    {
        var canvas = new AudioNodeCanvas(this, chain);
        nodeCanvas.Children.Add(canvas);
        nodeCanvas.Width = canvas.Width;
        nodeCanvas.Height = canvas.Height;
    }

    /// <summary>Synchronize canvas selection with the processor inspector.</summary>
    private void SelectAudioNode(AudioChain chain, int node, bool jump = false)
    {
        audioSelection = (chain.Clip, node);
        nodeCanvas.Children.OfType<AudioNodeCanvas>().FirstOrDefault()?.Redraw();
        if (jump) JumpToParameters(node == AudioSourceNode ? ClipMixTarget : (ulong)node);
    }

    /// <summary>Provide an inspector action for the selected audio node.</summary>
    private Button AudioInspectorButton(AudioChain chain, int node, string hint)
    {
        var button = ActionButton("↗", () => SelectAudioNode(chain, node, jump: true), hint);
        AutomationProperties.SetName(button, hint);
        button.Width = 30;
        button.Height = 28;
        button.Padding = new Thickness(4, 1);
        button.Background = Brushes.Transparent;
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    /// <summary>Expose editing actions appropriate to this position in the audio chain.</summary>
    private StackPanel AudioCanvasActions(AudioChain chain, int index)
    {
        var effect = chain.Effects[index];
        // Size the button and bind its accessible label and click handler.
        Button Action(string glyph, string hint, Action apply)
        {
            var button = ActionButton(glyph, apply, hint);
            AutomationProperties.SetName(button, hint);
            button.Width = 28;
            button.Height = 26;
            button.Padding = new Thickness(5, 1);
            return button;
        }
        var toggle = Action(effect.Enabled ? "●" : "○", effect.Enabled ? Labels.Bypass : Labels.Activate, () =>
        {
            audioSelection = (chain.Clip, index);
            ChangeAudio(() => document.EnableAudio(chain, index, !effect.Enabled));
        });
        // Change processor order relative to the selected index.
        Button Move(string glyph, int destination, string hint)
        {
            var button = Action(glyph, hint, () =>
            {
                audioSelection = (chain.Clip, destination);
                ChangeAudio(() => document.MoveAudio(chain, index, destination));
            });
            button.IsEnabled = destination >= 0 && destination < chain.Effects.Count;
            return button;
        }
        var actions = Row(toggle, Move("←", index - 1, Labels.Earlier), Move("→", index + 1, Labels.Later),
            Action("×", Labels.DeleteEffect, () =>
            {
                audioSelection = (chain.Clip, index);
                ChangeAudio(() => document.RemoveAudio(chain, index));
            }));
        actions.IsEnabled = !chain.Locked;
        return actions;
    }

    private sealed class AudioNodeCanvas : Canvas
    {
        private sealed record Node(int Id, Point Location, double Height);
        private sealed record Gesture(IPointer Pointer, Point Start, int Node, Point Anchor);
        private readonly Workspace owner;
        private readonly AudioChain chain;
        private Gesture? gesture;
        private bool moved;

        /// <summary>Initialize the canvas for a snapshot of the clip’s audio chain.</summary>
        internal AudioNodeCanvas(Workspace owner, AudioChain chain)
        {
            this.owner = owner;
            this.chain = chain;
            Focusable = true;
            NormalizeSelection();
            foreach (var key in owner.audioNodePositions.Keys
                .Where(key => key.Clip == chain.Clip && key.Node >= chain.Effects.Count).ToArray())
                owner.audioNodePositions.Remove(key);
            PointerMoved += OnMoved;
            PointerReleased += OnReleased;
            PointerCaptureLost += (_, e) =>
            {
                if (gesture?.Pointer == e.Pointer) gesture = null;
                moved = false;
            };
            KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || gesture is not { } current) return;
                owner.audioNodePositions[(chain.Clip, current.Node)] = current.Anchor;
                gesture = null;
                current.Pointer.Capture(null);
                moved = false;
                Redraw();
                e.Handled = true;
            };
            Redraw();
        }

        /// <summary>Construct a consistently styled node label.</summary>
        private static string Text(string key, string english, string chinese) =>
            Labels.Translate("avalonia." + key, Labels.Chinese ? chinese : english);

        /// <summary>Keep selection valid after effects are reordered or removed.</summary>
        private void NormalizeSelection()
        {
            if (owner.audioSelection is not { } selected || selected.Clip != chain.Clip)
            {
                owner.audioSelection = (chain.Clip, AudioSourceNode);
                return;
            }
            bool valid = selected.Node is AudioSourceNode or AudioOutputNode ||
                selected.Node >= 0 && selected.Node < chain.Effects.Count;
            if (!valid) owner.audioSelection = (chain.Clip, AudioSourceNode);
        }

        /// <summary>Resolve the displayed position for a signal-chain node.</summary>
        private Point Location(int node, int slot) =>
            owner.audioNodePositions.GetValueOrDefault((chain.Clip, node), new Point(24 + slot * AudioNodeStride, 64));

        /// <summary>Reserve space for the processor’s visible details.</summary>
        private double EffectHeight(int index)
        {
            var effect = chain.Effects[index];
            int rows = AudioChain.Controls(effect.Type).Count + (effect.Keys.Count > 0 ? 1 : 0);
            return 108 + rows * 22 + (effect.Type == AudioEffect.Ducking ? 62 : 0);
        }

        /// <summary>Rebuild cards and connections from the current chain.</summary>
        internal void Redraw()
        {
            Children.Clear();
            var nodes = new List<Node>
            {
                new(AudioSourceNode, Location(AudioSourceNode, 0), 118 + (chain.GainKeys.Count > 0 ? 22 : 0))
            };
            for (int i = 0; i < chain.Effects.Count; i++) nodes.Add(new(i, Location(i, i + 1), EffectHeight(i)));
            nodes.Add(new(AudioOutputNode, Location(AudioOutputNode, chain.Effects.Count + 1), 96));
            Width = Math.Max(800, nodes.Max(node => node.Location.X) + AudioNodeWidth + 36);
            Height = Math.Max(240, nodes.Max(node => node.Location.Y + node.Height) + 36);

            for (int i = 1; i < nodes.Count; i++) DrawWire(nodes[i - 1], nodes[i]);
            foreach (var node in nodes)
            {
                Control card;
                if (node.Id == AudioSourceNode) card = SourceCard(node);
                else if (node.Id == AudioOutputNode) card = OutputCard(node);
                else card = EffectCard(node);
                Place(card, node.Location.X, node.Location.Y);
            }
            foreach (var node in nodes)
            {
                if (node.Id != AudioSourceNode) DrawPort(node, input: true);
                if (node.Id != AudioOutputNode) DrawPort(node, input: false);
            }
        }

        /// <summary>Connect corresponding ports in canvas coordinates.</summary>
        private void DrawWire(Node from, Node to)
        {
            Point a = new(from.Location.X + AudioNodeWidth, from.Location.Y + 17);
            Point b = new(to.Location.X, to.Location.Y + 17);
            double bend = Math.Max(40, Math.Abs(b.X - a.X) * .45);
            bool bypassed = from.Id >= 0 && !chain.Effects[from.Id].Enabled;
            bool selected = owner.audioSelection is { } selection && selection.Clip == chain.Clip &&
                (selection.Node == from.Id || selection.Node == to.Id);
            var segment = new BezierSegment
            {
                Point1 = new Point(a.X + bend, a.Y), Point2 = new Point(b.X - bend, b.Y), Point3 = b
            };
            var figure = new PathFigure { StartPoint = a, IsClosed = false, Segments = new() { segment } };
            var path = new Avalonia.Controls.Shapes.Path
            {
                Data = new PathGeometry { Figures = new() { figure } },
                Stroke = bypassed ? Brushes.Gray : Panels.Accent,
                StrokeThickness = selected ? 2.75 : 2,
                Opacity = bypassed ? .65 : 1,
                IsHitTestVisible = false
            };
            if (bypassed) path.StrokeDashArray = [4, 3];
            Children.Add(path);
        }

        /// <summary>Place a connection point on a node boundary.</summary>
        private void DrawPort(Node node, bool input)
        {
            bool enabled = node.Id < 0 || chain.Effects[node.Id].Enabled;
            var port = new Ellipse
            {
                Width = 10, Height = 10, Fill = enabled ? Panels.Accent : Brushes.Gray,
                Stroke = Panels.GraphCanvas, StrokeThickness = 2
            };
            ToolTip.SetTip(port, Text("AudioSerialPort", "Serial signal · fixed connection order",
                "串行信号 · 固定连接顺序"));
            double x = node.Location.X + (input ? 0 : AudioNodeWidth) - 5;
            Place(port, x, node.Location.Y + 12);
        }

        /// <summary>Represent the input clip at the start of the chain.</summary>
        private Border SourceCard(Node node)
        {
            string gain = chain.Gain.ToString("0.###", CultureInfo.InvariantCulture) + "×";
            string pan = chain.Pan.ToString("0.###", CultureInfo.InvariantCulture);
            string fades = Fade(chain.FadeIn) + " / " + Fade(chain.FadeOut);
            var details = Details();
            details.Children.Add(SummaryLine(Text("AudioGain", "Gain", "增益") + "  " + gain, Labels.ClipGain));
            details.Children.Add(SummaryLine(Text("AudioPan", "Pan", "声像") + "  " + pan, Labels.ClipPan));
            details.Children.Add(SummaryLine(Text("AudioFades", "Fades", "淡入 / 淡出") + "  " + fades,
                Labels.FadeIn + " / " + Labels.FadeOut));
            if (chain.GainKeys.Count > 0)
                details.Children.Add(KeyLine(chain.GainKeys.Count, chain.GainKeys.Select(key => key.Value)));
            return Card(node, Labels.ClipMix, true, details, Labels.ClipMix);
        }

        /// <summary>Represent the final output after all processors.</summary>
        private Border OutputCard(Node node)
        {
            var details = Details();
            string outputHint = Text("AudioOutputHint", "Final output of this clip's serial audio chain",
                "该片段串行音频链的最终输出");
            details.Children.Add(SummaryLine(outputHint, outputHint));
            details.Children.Add(SummaryLine(Labels.AudioEffects + " · " + chain.Effects.Count, Labels.AudioEffects));
            return Card(node, Text("AudioOutput", "Audio output", "音频输出"), true, details);
        }

        /// <summary>Show one indexed processor and its current bypass state.</summary>
        private Border EffectCard(Node node)
        {
            int index = node.Id;
            var effect = chain.Effects[index];
            string effectName = Labels.AudioName(effect.Type);
            var details = Details();
            string state = effect.Enabled ? Text("AudioEnabled", "Enabled", "已启用") :
                Text("AudioBypassed", "Bypassed", "已旁路");
            details.Children.Add(SummaryLine((effect.Enabled ? "●  " : "○  ") + state, effectName,
                effect.Enabled ? Panels.AudioEnabled : Panels.AudioBypassed));
            foreach (var control in AudioChain.Controls(effect.Type))
            {
                double value = effect.Values[control.Id];
                string label = CompactLabel(Labels.AudioParameter(effect.Type, control.Id));
                string text = label + "  " + Value(control.Id, value);
                if (effect.Keys.Count > 0) text += "  ◆";
                string tip = FormattableString.Invariant(
                    $"{Labels.AudioParameter(effect.Type, control.Id)}: {value:R} [{control.Minimum}, {control.Maximum}]");
                details.Children.Add(SummaryLine(text, tip, effect.Enabled ? null : Panels.AudioMuted));
            }
            if (effect.Keys.Count > 0)
                details.Children.Add(KeyLine(effect.Keys.Count, effect.Keys.Select(key => key.Value)));
            if (effect.Type == AudioEffect.Ducking) details.Children.Add(owner.SidechainControl(chain, index));
            details.Children.Add(owner.AudioCanvasActions(chain, index));
            return Card(node, $"{index + 1}. {effectName}", effect.Enabled, details,
                Labels.EditParameters, effectName);
        }

        /// <summary>Create a shared card surface for audio graph nodes.</summary>
        private Border Card(Node node, string title, bool enabled, StackPanel details,
            string? inspectorHint = null, string? type = null)
        {
            bool selected = owner.audioSelection == (chain.Clip, node.Id);
            var heading = new TextBlock
            {
                Text = title, FontSize = 12, FontWeight = FontWeight.SemiBold,
                Foreground = enabled || selected ? Panels.Text : Panels.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            };
            var drag = new Border
            {
                Background = Brushes.Transparent, Padding = new Thickness(13, 0, 4, 0), Child = heading
            };
            string dragHint = Text("AudioDragNode", "Drag to move · click to select", "拖动移动 · 点击选择");
            ToolTip.SetTip(drag, string.IsNullOrEmpty(type) ? dragHint : type + "\n" + dragHint);
            AttachDrag(drag, node);
            var header = new Grid
            {
                Height = 34, ColumnDefinitions = new("*,Auto"),
                Background = selected ? Panels.NodeSelected : node.Id == AudioSourceNode ? Panels.NodeClip :
                    node.Id == AudioOutputNode ? Panels.NodeOutput : enabled ? Panels.NodeEffect : Panels.NodeDisabled
            };
            header.Children.Add(drag);
            if (inspectorHint != null)
            {
                var jump = owner.AudioInspectorButton(chain, node.Id, inspectorHint);
                if (node.Id >= 0) jump.IsEnabled = chain.Effects[node.Id].Values.Count > 0;
                Grid.SetColumn(jump, 1);
                header.Children.Add(jump);
            }
            var body = new StackPanel { Children = { header, details } };
            var card = new Border
            {
                Width = AudioNodeWidth, Background = enabled ? Panels.NodeCard : Panels.NodeCardOff,
                BorderBrush = selected ? Panels.Accent : enabled ? Panels.NodeBorder : Brushes.Gray,
                BorderThickness = new Thickness(selected ? 2 : 1), CornerRadius = new CornerRadius(5),
                ClipToBounds = true, Child = body
            };
            ToolTip.SetTip(card, type ?? title);
            return card;
        }

        /// <summary>Build the per-processor detail rows.</summary>
        private static StackPanel Details() => new() { Margin = new Thickness(10, 6, 10, 9), Spacing = 3 };

        /// <summary>Summarize current settings within a node card.</summary>
        private static TextBlock SummaryLine(string text, string tip, IBrush? foreground = null)
        {
            var line = new TextBlock
            {
                Text = text, FontSize = 11, Foreground = foreground ?? Panels.NodeText,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = AudioNodeWidth - 20,
                MinHeight = 18
            };
            ToolTip.SetTip(line, tip);
            return line;
        }

        /// <summary>Show the automation state associated with the selected processor.</summary>
        private static TextBlock KeyLine(int count, IEnumerable<string> values)
        {
            string label = Text("AudioKeyframes", "Keyframes", "关键帧");
            return SummaryLine($"◆ {label} · {count}", label + "\n" + string.Join("\n", values),
                Panels.Icon);
        }

        /// <summary>Shorten labels to fit the node surface.</summary>
        private static string CompactLabel(string label)
        {
            foreach (string suffix in new[] { " (dB)", " (ms)", " (×)", "（dB）", "（ms）", "（×）" })
                if (label.EndsWith(suffix, StringComparison.Ordinal)) return label[..^suffix.Length];
            return label;
        }

        /// <summary>Format a control value for compact display.</summary>
        private static string Value(string id, double value)
        {
            string number = value.ToString("0.###", CultureInfo.InvariantCulture);
            if (id.EndsWith("_db", StringComparison.Ordinal)) return number + " dB";
            if (id.EndsWith("_ms", StringComparison.Ordinal)) return number + " ms";
            if (id == "volume_in") return number + "×";
            if (id == "ratio") return number + ":1";
            return number;
        }

        /// <summary>Represent fade timing in the audio node summary.</summary>
        private static string Fade(Rational value) =>
            (value.Numerator / (double)value.Denominator).ToString("0.###", CultureInfo.InvariantCulture) + " s";

        /// <summary>Capture node movement independently of the processing order.</summary>
        private void AttachDrag(Control handle, Node node)
        {
            handle.Cursor = new Cursor(StandardCursorType.SizeAll);
            handle.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed || gesture != null) return;
                gesture = new Gesture(e.Pointer, e.GetPosition(this), node.Id, node.Location);
                moved = false;
                owner.audioSelection = (chain.Clip, node.Id);
                e.Pointer.Capture(this);
                Focus();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        /// <summary>Update the card position while the drag owns the pointer.</summary>
        private void OnMoved(object? sender, PointerEventArgs e)
        {
            if (gesture is not { } current || current.Pointer != e.Pointer) return;
            if (owner.audioChain != chain)
            {
                gesture = null;
                e.Pointer.Capture(null);
                return;
            }
            Vector delta = e.GetPosition(this) - current.Start;
            if (!moved && delta.Length < 4) return;
            moved = true;
            owner.audioNodePositions[(chain.Clip, current.Node)] = new Point(
                Math.Max(12, current.Anchor.X + delta.X), Math.Max(48, current.Anchor.Y + delta.Y));
            Redraw();
            e.Handled = true;
        }

        /// <summary>End the drag and release pointer ownership.</summary>
        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (gesture is not { } current || current.Pointer != e.Pointer ||
                e.InitialPressMouseButton != MouseButton.Left) return;
            bool click = !moved;
            gesture = null;
            moved = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            if (click && owner.audioChain == chain) owner.SelectAudioNode(chain, current.Node);
        }

        /// <summary>Place a card using its canvas coordinates.</summary>
        private void Place(Control control, double x, double y)
        {
            Canvas.SetLeft(control, x);
            Canvas.SetTop(control, y);
            Children.Add(control);
        }
    }
}
