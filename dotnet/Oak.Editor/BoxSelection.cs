using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

internal static class BoxSelection
{
    /// <summary>Attach marquee selection to the timeline surface.</summary>
    internal static void Attach(Control surface, Canvas overlay, Func<bool> enabled,
        Action<Rect?, KeyModifiers, Point> finish)
    {
        Point start = default;
        IPointer? pointer = null;
        KeyModifiers modifiers = default;
        var shape = new Border { BorderBrush = Panels.Accent, BorderThickness = new Thickness(1),
            Background = Brush.Parse("#4073C6A3"), IsHitTestVisible = false };
        surface.PointerPressed += (_, e) =>
        {
            if (pointer != null || !enabled() || !e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed ||
                e.Source is Visual v && v.GetSelfAndVisualAncestors().TakeWhile(x => x != surface).OfType<Button>().Any())
                return;
            start = e.GetPosition(surface);
            modifiers = e.KeyModifiers;
            pointer = e.Pointer;
            pointer.Capture(surface);
            e.Handled = true;
        };
        // Normalize the selection rectangle for either drag direction.
        Rect? Area(Point end)
        {
            if (((Vector)(end - start)).Length < 4) return null;
            return new Rect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
                Math.Max(1, Math.Abs(end.X - start.X)), Math.Max(1, Math.Abs(end.Y - start.Y)));
        }
        // Remove transient selection visuals.
        void Clear()
        {
            overlay.Children.Remove(shape);
            pointer = null;
        }
        surface.PointerCaptureLost += (_, e) => { if (pointer == e.Pointer) Clear(); };
        surface.PointerMoved += (_, e) =>
        {
            if (e.Pointer != pointer) return;
            if (Area(e.GetPosition(surface)) is not { } rect) { overlay.Children.Remove(shape); return; }
            if (!overlay.Children.Contains(shape)) overlay.Children.Add(shape);
            Canvas.SetLeft(shape, rect.X);
            Canvas.SetTop(shape, rect.Y);
            shape.Width = rect.Width;
            shape.Height = rect.Height;
            e.Handled = true;
        };
        surface.PointerReleased += (_, e) =>
        {
            if (e.Pointer != pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            var area = Area(e.GetPosition(surface));
            Clear();
            e.Pointer.Capture(null);
            finish(area, modifiers, start);
            e.Handled = true;
        };
    }

    /// <summary>Find timeline items intersecting the current marquee.</summary>
    internal static IEnumerable<T> Hits<T>(Control root, IReadOnlyDictionary<T, Button> items, Rect rect) where T : notnull
    {
        foreach (var (id, button) in items)
            if (button.IsEnabled && button.TranslatePoint(default, root) is { } p &&
                rect.Intersects(new Rect(p, button.Bounds.Size))) yield return id;
    }

    /// <summary>Update selection feedback as the captured pointer moves.</summary>
    internal static void Update<T>(HashSet<T> selection, IEnumerable<T> hits, KeyModifiers modifiers)
    {
        if ((modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) selection.SymmetricExceptWith(hits);
        else
        {
            if (!modifiers.HasFlag(KeyModifiers.Shift)) selection.Clear();
            selection.UnionWith(hits);
        }
    }
}
