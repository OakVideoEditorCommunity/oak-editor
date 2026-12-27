using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

namespace Oak.Views;

/// <summary>Read-only clip overview. Scrubbing changes only the delivery preview.</summary>
public sealed class DeliveryTracks : Control
{
    private static readonly IBrush Video = Brush.Parse("#316F57");
    private static readonly IBrush Audio = Brush.Parse("#286553");
    private readonly List<(int Lane, long Start, long End, IBrush Brush)> clips = [];
    private int lanes;
    private long length;
    private Slider? slider;

    internal void BindSequence(IEnumerable<TimelineTrack> tracks, Rational rate, long count, Slider scrub)
    {
        length = count;
        slider = scrub;
        foreach (var track in tracks)
        {
            int before = clips.Count;
            foreach (var block in track.Blocks.Where(b => b.IsClip))
                clips.Add((lanes, FrameTime.Count(block.Start, rate), FrameTime.Count(block.End, rate),
                    !block.Enabled || track.Muted ? Brushes.Gray : track.Media == TrackMedia.Audio ? Audio : Video));
            if (clips.Count > before) lanes++;
        }
        IsVisible = lanes > 0 && count > 0;
        scrub.ValueChanged += (_, _) => InvalidateVisual();
        void Seek(double x) => scrub.Value = Math.Round(Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1) * scrub.Maximum);
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Pointer.Capture(this);
            Seek(e.GetPosition(this).X);
        };
        PointerMoved += (_, e) => { if (e.Pointer.Captured == this) Seek(e.GetPosition(this).X); };
        PointerReleased += (_, e) => { if (e.Pointer.Captured == this) e.Pointer.Capture(null); };
    }

    public override void Render(DrawingContext context)
    {
        if (length <= 0 || lanes == 0 || slider == null) return;
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        double dx = Bounds.Width / length, dy = Bounds.Height / lanes;
        foreach (var clip in clips)
            context.FillRectangle(clip.Brush, new Rect(clip.Start * dx, clip.Lane * dy,
                Math.Max(1, (clip.End - clip.Start) * dx - 1), Math.Max(1, dy - 1)), 2);
        context.FillRectangle(Brushes.White, new Rect(slider.Value * dx, 0, 2, Bounds.Height));
    }
}
