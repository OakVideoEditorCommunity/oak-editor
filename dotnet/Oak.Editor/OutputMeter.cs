using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed class OutputMeter : Grid
{
    private readonly Bars bars = new();
    private readonly List<TextBlock> labels = [];
    internal StereoPeaks Levels => bars.Levels;

    /// <summary>Initialize meter geometry and theme.</summary>
    public OutputMeter()
    {
        Width = 30;
        Background = Panels.Surface;
        ToolTip.SetTip(this, Labels.OutputPeaks);
        AutomationProperties.SetName(this, Labels.OutputPeaks);
        var scale = new Grid { RowDefinitions = new("*,*,*,*,*,*"), Margin = new Thickness(1, 1, 12, 1) };
        for (int i = 0; i <= 6; i++)
        {
            var label = new TextBlock
            {
                Text = (-6 * i).ToString(), Foreground = Panels.Muted, FontSize = 9,
                VerticalAlignment = i == 6 ? Avalonia.Layout.VerticalAlignment.Bottom : Avalonia.Layout.VerticalAlignment.Top
            };
            labels.Add(label);
            SetRow(label, Math.Min(5, i));
            scale.Children.Add(label);
        }
        Children.Add(scale);
        Children.Add(bars);
    }

    /// <summary>Resolve meter colors for the active theme.</summary>
    internal void ApplyTheme()
    {
        Background = Panels.Surface;
        foreach (var label in labels) label.Foreground = Panels.Muted;
    }

    /// <summary>Update channel levels and request a repaint.</summary>
    internal void Set(StereoPeaks levels)
    {
        if (bars.Levels == levels) return;
        bars.Levels = levels;
        bars.InvalidateVisual();
    }

    private sealed class Bars : Control
    {
        private static readonly IBrush Empty = Brush.Parse("#151515");
        private static readonly IBrush Signal = Brush.Parse("#62C453");
        private static readonly IBrush Hot = Brush.Parse("#EAB745");
        private static readonly IBrush Warning = Brush.Parse("#E45E54");
        internal StereoPeaks Levels = StereoPeaks.Silence;

        /// <summary>Paint channel scales and signal levels.</summary>
        public override void Render(DrawingContext context)
        {
            double height = Bounds.Height - 12;
            if (height <= 0) return;
            // Map one channel from decibels to bar height.
            void Draw(double x, double db)
            {
                context.FillRectangle(Empty, new Rect(x, 6, 4, height));
                double active = height * PlaybackLevels.Fraction(db);
                // Clip each color band to the active signal.
                void Band(IBrush brush, double from, double to)
                {
                    double top = Math.Min(active, to * height);
                    if (top > from * height)
                        context.FillRectangle(brush, new Rect(x, 6 + height - top, 4, top - from * height));
                }
                Band(Signal, 0, 2.0 / 3);
                Band(Hot, 2.0 / 3, 5.0 / 6);
                Band(Warning, 5.0 / 6, 1);
            }
            Draw(18, Levels.Left);
            Draw(24, Levels.Right);
        }
    }
}
