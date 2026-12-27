using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Oak.Application;

internal sealed class ColorWheelControl : Avalonia.Controls.Control
{
    private const int Segments = 48, Rings = 8;
    private IPointer? dragging;
    private RgbaColor value;

    /// <summary>Initialize the hue and saturation control with its change callback.</summary>
    internal ColorWheelControl(RgbaColor color)
    {
        Width = Height = 84;
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        value = InspectorColorMath.Clamp(color);
    }

    internal event Action<RgbaColor>? ColorChanged;
    internal event Action? GestureStarted;
    internal event Action<bool>? GestureEnded;

    internal RgbaColor Value
    {
        get => value;
        set
        {
            this.value = InspectorColorMath.Clamp(value);
            InvalidateVisual();
        }
    }

    /// <summary>Begin a captured wheel gesture at the pointer position.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEffectivelyEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        e.Handled = true;
        if (e.ClickCount >= 2)
        {
            SetColor(InspectorColorMath.WheelToColor(0, 0) with { A = value.A });
            return;
        }
        dragging = e.Pointer;
        e.Pointer.Capture(this);
        GestureStarted?.Invoke();
        ApplyPointer(e.GetPosition(this));
    }

    /// <summary>Apply motion only while the wheel owns the drag.</summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragging != e.Pointer || !IsEffectivelyEnabled) return;
        ApplyPointer(e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>Finish the gesture and release the captured pointer.</summary>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (dragging != e.Pointer) return;
        ApplyPointer(e.GetPosition(this));
        dragging = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        GestureEnded?.Invoke(true);
    }

    /// <summary>Abandon the active drag when capture moves elsewhere.</summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (dragging != e.Pointer) return;
        dragging = null;
        GestureEnded?.Invoke(false);
    }

    /// <summary>Translate local coordinates to a wheel position and update the color.</summary>
    private void ApplyPointer(Point point)
    {
        var position = InspectorColorMath.PointToWheel(point.X, point.Y, Bounds.Width, Bounds.Height);
        SetColor(InspectorColorMath.WheelToColor(position.Angle, position.Radius) with { A = value.A });
    }

    /// <summary>Reflect an external color change in the wheel marker.</summary>
    private void SetColor(RgbaColor color)
    {
        if (color == value) return;
        value = color;
        InvalidateVisual();
        ColorChanged?.Invoke(value);
    }

    /// <summary>Draw the wheel and its current selection.</summary>
    public override void Render(DrawingContext context)
    {
        double diameter = Math.Min(Bounds.Width, Bounds.Height);
        if (diameter <= 0) return;
        double radiusPixels = diameter * .5;
        var center = new Point(Bounds.Width * .5, Bounds.Height * .5);
        // Sample the wheel color at a local point.
        Point At(double angle, double radius)
        {
            double radians = angle * Math.PI / 180;
            return new(center.X + Math.Cos(radians) * radius * radiusPixels,
                center.Y - Math.Sin(radians) * radius * radiusPixels);
        }
        for (int ring = 0; ring < Rings; ring++)
        for (int segment = 0; segment < Segments; segment++)
        {
            double inner = (double)ring / Rings, outer = (double)(ring + 1) / Rings;
            double start = (double)segment / Segments * 360, end = (double)(segment + 1) / Segments * 360;
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.BeginFigure(At(start, inner), true);
                path.LineTo(At(start, outer));
                path.LineTo(At(end, outer));
                path.LineTo(At(end, inner));
                path.EndFigure(true);
            }
            var cell = InspectorColorMath.WheelToColor((start + end) * .5, (inner + outer) * .5);
            context.DrawGeometry(new SolidColorBrush(MediaColor(cell)), null, geometry);
        }
        var position = InspectorColorMath.ColorToWheel(value);
        var indicator = At(position.Angle, position.Radius);
        context.DrawEllipse(null, new Pen(Brushes.Black, 2.5), indicator, 6, 6);
        context.DrawEllipse(null, new Pen(Brushes.White, 1.5), indicator, 5, 5);
        context.DrawEllipse(null, new Pen(Brushes.Gray, 1), center, radiusPixels - .5, radiusPixels - .5);
    }

    /// <summary>Convert a normalized color to Avalonia channels.</summary>
    private static Color MediaColor(RgbaColor color) => Color.FromArgb(
        Channel(color.A), Channel(color.R), Channel(color.G), Channel(color.B));

    /// <summary>Scale a wheel component to an eight-bit display value.</summary>
    private static byte Channel(double value) =>
        (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);
}
