using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Globalization;
using System.Text.Json.Nodes;

namespace OakEffects;

// Port connections are edits to Quercus' tree. Fan-out creates independent
// subtrees. Effect nodes use the native single-input stack order.
public sealed class NodeBoard : Control
{
    internal sealed class Card(string title, string detail, JsonNode? data, Point origin, params Card[] inputs)
    {
        public string Title = title, Detail = detail;
        public Point Origin = origin;
        public JsonNode? Data = data;
        public Card[] Inputs = inputs;
        public Point Output => Origin + new Point(148, 42);
        public Point Input(int i) => Origin + new Point(0, Inputs.Length == 2 ? 32 + i * 22 : 42);
    }
    readonly List<Card> cards = [];
    internal Card? Selected;
    internal event Action? Picked;
    internal event Action<Card, Card>? Connect;
    internal bool Effects;
    internal void SelectEffect(int index)
    {
        Selected = cards.Where(c => c.Data != null).ElementAtOrDefault(index);
        Picked?.Invoke();
        InvalidateVisual();
    }
    Card? moving, source;
    Point offset, cursor;
    internal void Build(JsonNode tree, string target, bool effects)
    {
        Effects = effects;
        cards.Clear();
        moving = source = null;
        int bottom = 0;
        Card Walk(JsonNode n, int level)
        {
            string op = n is JsonObject o ? o.First().Key : n.ToString();
            string label = op switch
            {
                "add" => "+",
                "mul" => "×",
                "div" => "÷",
                _ => L.T(op)
            };
            Card[] inputs = op switch
            {
                "sin" or "cos" or "value_at_time" => [Walk(n[op]!, level + 1)],
                "add" or "mul" or "div" => [Walk(n[op]![0]!, level + 1), Walk(n[op]![1]!, level + 1)],
                _ => []
            };
            var detail = inputs.Length == 0 ? Formula.Print(n) : op;
            double y = inputs.Length == 0 ? 32 + bottom++ * 98 : inputs.Average(i => i.Origin.Y);
            var card = new Card(label, detail, n, new(-level * 196, y), inputs);
            cards.Add(card);
            return card;
        }
        Card last;
        if (effects)
        {
            last = new Card(L.T("Source"), target, null, new(26, 88));
            cards.Add(last);
            foreach (var effect in tree.AsArray())
            {
                var name = effect!["type_id"]!.ToString().Split('.').Last();
                var title = EditorEffectName(name);
                last = new Card(title, effect["enabled"]?.GetValue<bool>() == false ? L.T("Bypassed") : L.T("Enabled"), effect, last.Origin + new Point(196, 0), last);
                cards.Add(last);
            }
            Selected = cards.Skip(1).FirstOrDefault();
        }
        else
        {
            last = Walk(tree, 0);
            double shift = 26 - cards.Min(c => c.Origin.X);
            foreach (var c in cards)
                c.Origin += new Point(shift, 0);
            Selected = last;
        }
        cards.Add(new Card(L.T("Output"), target, null, last.Origin + new Point(196, 0), last));
        Width = Math.Max(940, cards.Max(c => c.Origin.X) + 210);
        Height = Math.Max(340, cards.Max(c => c.Origin.Y) + 118);
        InvalidateVisual();
        Picked?.Invoke();
    }
    internal Func<string, string> EditorEffectName = L.T;
    static readonly IBrush Mint = Brush.Parse("#94DBBB"), Green = Brush.Parse("#80D8C0"), Quiet = Brush.Parse("#B9C1D1");
    internal static void Wire(DrawingContext dc, Point a, Point b, IBrush ink) =>
        dc.DrawGeometry(null, new Pen(ink, 1.8), WirePath(a,b));
    internal static StreamGeometry WirePath(Point a,Point b)
    {
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(a, false);
            double dx = Math.Max(28, Math.Abs(a.X - b.X) * .5);
            g.CubicBezierTo(a + new Point(dx, 0), b - new Point(dx, 0), b);
            g.EndFigure(false);
        }
        return path;
    }
    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Brush.Parse("#191B1E"), new Rect(Bounds.Size));
        var dots = Brush.Parse("#34363B");
        if (Bounds.Width * Bounds.Height < 3000000)
            for (int x = 10; x < Bounds.Width; x += 22)
                for (int y = 10; y < Bounds.Height; y += 22)
                    dc.FillRectangle(dots, new Rect(x, y, 1.5, 1.5));
        foreach (var card in cards)
            for (int i = 0; i < card.Inputs.Length; i++)
                Wire(dc, card.Inputs[i].Output, card.Input(i), Effects ? Green : Mint);
        foreach (var card in cards)
        {
            var p = card.Origin;
            var accent = card.Data == null ? Brush.Parse("#8CBDF8") : Effects ? Green : Mint;
            dc.DrawRectangle(Brush.Parse("#2C3036"), new Pen(card == Selected ? accent : Brush.Parse("#484F5A"), card == Selected ? 2 : 1), new Rect(p, new Size(148, 72)), 6, 6);
            dc.FillRectangle(Brush.Parse(card.Data == null ? "#354965" : Effects ? "#32564D" : "#28543F"), new Rect(p + new Point(2, 2), new Size(144, 23)), 3);
            void Label(string s, int y, IBrush color)
            {
                using var guard = dc.PushClip(new Rect(p.X + 10, p.Y + y, 130, 21));
                dc.DrawText(new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 13, color), p + new Point(12, y));
            }
            Label(card.Title, 5, Brushes.White);
            Label(card.Detail, 36, Quiet);
            for (int i = 0; i < card.Inputs.Length; i++)
                dc.DrawEllipse(accent, null, card.Input(i), 5, 5);
            if (card != cards[^1])
                dc.DrawEllipse(accent, null, card.Output, 5, 5);
        }
        if (source != null)
            Wire(dc, source.Output, cursor, Brushes.White);
    }
    static bool Near(Point a, Point b) => ((Vector)(a - b)).Length <= 10;
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        cursor = e.GetPosition(this);
        foreach (var c in cards.AsEnumerable().Reverse())
        {
            if (!Effects && c.Data != null && Near(cursor, c.Output))
                source = c;
            else if (new Rect(c.Origin, new Size(148, 72)).Contains(cursor))
            {
                moving = c;
                offset = cursor - c.Origin;
            }
            else
                continue;
            if (c.Data != null)
            {
                Selected = c;
                Picked?.Invoke();
            }
            GestureCapture.Start(this,e.Pointer);
            InvalidateVisual();
            return;
        }
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured != this)
            return;
        cursor = e.GetPosition(this);
        if (moving != null)
        {
            var p = cursor - offset;
            moving.Origin = new(Math.Clamp(p.X, 10, Width - 160), Math.Clamp(p.Y, 10, Height - 84));
        }
        InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this)
            return;
        var wire = source;
        var item = moving;
        cursor = e.GetPosition(this);
        e.Pointer.Capture(null);
        if (wire != null)
        {
            foreach (var c in cards)
                for (int i = 0; i < c.Inputs.Length; i++)
                    if (Near(cursor, c.Input(i)))
                    {
                        Connect?.Invoke(wire, c.Inputs[i]);
                        return;
                    }
        }
        if (Effects && item?.Data != null)
        {
            var dest = cards.Where(c => c.Data != null).MinBy(c => Math.Abs(cards.IndexOf(c) * 196 + 26 - item.Origin.X));
            if (dest != null && dest != item)
                Connect?.Invoke(item, dest);
        }
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        moving = source = null;
        InvalidateVisual();
    }
}
