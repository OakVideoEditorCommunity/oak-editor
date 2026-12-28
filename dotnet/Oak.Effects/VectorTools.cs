using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace OakEffects;

public sealed partial class EffectsView
{
    IPointer? pen;
    long sketchVersion;
    void AddVector(object? sender, RoutedEventArgs e) => VectorButton.Flyout!.ShowAt(VectorButton);

    void CreateVector(object? sender, RoutedEventArgs e)
    {
        VectorButton.Flyout!.Hide();
        if (sender is not Button { Tag: string kind }) return;
        if (kind != "Freehand")
        {
            InsertShape(kind);
            return;
        }
        RevealPreview?.Invoke();
        vm.Playing = false;
        sketchVersion = vm.Version;
        Sketch.IsVisible = true;
        Dispatcher.UIThread.Post(() => { if (Sketch.IsVisible) Sketch.Focus(); }, DispatcherPriority.Input);
    }

    void InsertShape(string kind, IReadOnlyList<Point>? points = null) => Change(() =>
    {
        vm.Add(LayerFactory.Shape(vm.NextId,vm.Width,vm.Height,kind,(int)(PolygonSides.Value ?? 5),points));
        Paths.Motion = false;
        PathToggle.IsChecked = Paths.IsVisible = kind is "Freehand" or "Straight line";
        Paths.Refresh();
    });

    Rect SketchBounds()
    {
        double scale = Math.Min(Sketch.Bounds.Width/vm.Width, Sketch.Bounds.Height/vm.Height);
        var size = new Size(vm.Width*scale,vm.Height*scale);
        return new Rect(Sketch.Bounds.Size).CenterRect(new Rect(size));
    }

    void StartSketch(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        if (!e.GetCurrentPoint(Sketch).Properties.IsLeftButtonPressed) { CancelSketch(); return; }
        var p = e.GetPosition(Sketch);
        if (pen != null || !SketchBounds().Contains(p)) return;
        Sketch.Focus();
        Ink.Points.Clear();
        Ink.Points.Add(p);
        pen = e.Pointer;
        pen.Capture(Sketch);
    }

    void MoveSketch(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != pen) return;
        var b = SketchBounds();
        var p = e.GetPosition(Sketch);
        p = new Point(Math.Clamp(p.X,b.Left,b.Right), Math.Clamp(p.Y,b.Top,b.Bottom));
        var points = Ink.Points;
        if (((Vector)(p-points[^1])).Length < 2) return;
        if (points.Count == 4096)
            Ink.Points = new Points(points.Where((_,i) => i%2 == 0));
        Ink.Points.Add(p);
    }

    void EndSketch(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != pen) return;
        e.Handled = true;
        MoveSketch(sender,e);
        var b = SketchBounds();
        var points = Ink.Points.Select(p => new Point((p.X-b.Left)*vm.Width/b.Width,
            (p.Y-b.Top)*vm.Height/b.Height)).ToArray();
        CancelSketch();
        if (points.Length >= 2 && sketchVersion == vm.Version && b.Width > 0 && b.Height > 0)
            InsertShape("Freehand",points);
    }

    void SketchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        CancelSketch();
    }
    void SketchBlur(object? sender, RoutedEventArgs e) => CancelSketch();
    void LostSketch(object? sender, PointerCaptureLostEventArgs e) => CancelSketch();
    void CancelSketch()
    {
        var pointer = pen;
        pen = null;
        Ink.Points.Clear();
        Sketch.IsVisible = false;
        if (pointer?.Captured == Sketch) pointer?.Capture(null);
    }
}
