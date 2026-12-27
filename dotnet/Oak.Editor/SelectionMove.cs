using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Quercus;

internal sealed partial class TimelineView
{
    private sealed record CueGroup(Captions Before, HashSet<Guid> Ids, int? Leader,
        (CaptionCue Cue, int Track)[] Items);
    private int cueOffset;
    internal event Action<ClipMove, long, ClipMove.Transfer?, Captions, Guid[], int>? MoveWithCaptions;

    /// <summary>Snapshot selected subtitle positions at gesture start.</summary>
    private CueGroup? CaptureCues(int? leader)
    {
        if (captions == null || selectedCues.Count == 0) return null;
        var ids = selectedCues.ToHashSet();
        var items = captions.Tracks.SelectMany((t, i) => t.Cues.Where(c => ids.Contains(c.Id))
            .Select(c => (c, i))).ToArray();
        return new(captions, ids, leader, items);
    }

    // Use a single time delta, regardless of whether the pointer started on a
    // caption or on media. Only tracks of the dragged kind shift vertically.
    /// <summary>Draw a shared drag preview for selected items.</summary>
    private long? DrawGroup(Drag d, CueGroup group, Point point, double dx)
    {
        double unit = pixelsPerSecond * rate.Denominator / rate.Numerator;
        int row = (int)Math.Floor((point.Y - RulerHeight) / RowHeight);
        bool valid = row >= 0 && row < trackRows.Count && d.Error == null &&
            group.Items.Length == group.Ids.Count && ReferenceEquals(group.Before, captions);
        transfer = null;
        cueOffset = 0;
        if (valid && group.Leader is int index)
        {
            var lane = snapshot.Single(t => t.Id == trackRows[row]);
            valid = lane.Media == TrackMedia.Subtitle;
            cueOffset = lane.Index - index;
        }
        else if (valid && d.Plan != null && d.Plan.Moving.Single(b => b.Id == d.Clip).Track != trackRows[row])
            transfer = new(d.Clip, trackRows[row]);

        long min = -group.Items.Min(x => x.Cue.Start);
        long request = Math.Max(min, (long)Math.Round(dx / unit, MidpointRounding.AwayFromZero));
        long? delta = d.Plan == null ? request : d.Plan.Preview(request, d.Anchor, d.Tolerance, transfer);
        if (delta < min && d.Plan != null) delta = d.Plan.Preview(min, d.Anchor, 0, transfer);
        valid &= delta.HasValue && group.Items.All(x => !CueLocked(x.Track) &&
            (uint)(x.Track + cueOffset) < group.Before.Tracks.Count && !CueLocked(x.Track + cueOffset) &&
            x.Cue.End + delta <= int.MaxValue);
        var mapping = transfer is { } target ? d.Plan?.Destinations(target) : null;
        int n = 0;
        // Reuse a preview rectangle for each moving item.
        void Ghost(Button button, int offset)
        {
            if (n == preview.Children.Count)
                preview.Children.Add(new Border { Width = button.Width, Height = button.Height, Opacity = .65,
                    BorderThickness = new Thickness(2), BorderBrush = Brushes.White });
            var ghost = (Border)preview.Children[n++];
            Canvas.SetTop(ghost, Canvas.GetTop(button) + offset * RowHeight);
            Canvas.SetLeft(ghost, Canvas.GetLeft(button) + (delta ?? request) * unit);
            ghost.Background = valid ? Brushes.DodgerBlue : Brushes.IndianRed;
        }
        if (d.Plan != null)
            foreach (var block in d.Plan.Moving)
                Ghost(clipButtons[block.Id], mapping?.ContainsKey(block.Track) == true ?
                    trackRows.IndexOf(mapping[block.Track]) - trackRows.IndexOf(block.Track) : 0);
        foreach (var item in group.Items)
            Ghost(cueButtons[item.Cue.Id].Button, -cueOffset);
        return valid ? delta : null;
    }
}
