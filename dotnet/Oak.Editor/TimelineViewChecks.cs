using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class TimelineView
{
    /// <summary>Exercise selection across targeted tracks.</summary>
    internal static void VerifyTargetSelection()
    {
        // Build a track for the selection fixture.
        static TimelineTrack Track(ulong id, TrackMedia media, bool locked = false) =>
            new(id, media, (int)id, [new TimelineBlock(100 + id, $"target-{id}", new(0, 1), new(10, 1), true)],
                locked, false, false);
        var tracks = new[]
        {
            Track(1, TrackMedia.Video), Track(2, TrackMedia.Audio, locked: true),
            Track(3, TrackMedia.Audio), Track(4, TrackMedia.Subtitle)
        };
        var all = TargetTracks(tracks, new HashSet<ulong>());
        if (!all.SetEquals([1, 2, 3, 4])) throw new Exception("Default target tracks");
        var excluded = new HashSet<ulong> { 3 };
        var selected = TargetTracks(tracks, excluded);
        if (!selected.SetEquals([1, 2, 4])) throw new Exception("Target track opt-out");
        var hits = EditorSession.TargetClips(tracks, selected, new(5, 1));
        if (!hits.SequenceEqual([101UL])) throw new Exception("Locked or excluded split target");
        var added = tracks.Append(Track(5, TrackMedia.Video)).ToArray();
        if (!TargetTracks(added, excluded).SetEquals([1, 2, 4, 5])) throw new Exception("New track target default");
        var removed = tracks.Where(t => t.Id != 3).ToArray();
        if (!TargetTracks(removed, excluded).SetEquals([1, 2, 4])) throw new Exception("Deleted track target cleanup");
        if (TargetTracks(tracks, all).Count != 0 ||
            EditorSession.TargetClips(tracks, new HashSet<ulong>(), new(5, 1)).Length != 0)
            throw new Exception("Empty targets must not fall back to all tracks");
        if (SelectionTrack(tracks, 101) != 1 || SelectionTrack(tracks, 103) != 3 ||
            SelectionTrack(tracks, 999) != null)
            throw new Exception("Clip track selection");
        var view = new TimelineView(null!, _ => { }, new(), new(), new(), new(), new());
        view.Load(null, tracks, new(60, 1));
        view.selectedClips.Add(101);
        view.PrimaryClip = 101;
        view.PaintSelection();
        if (view.SelectedTrack != 1) throw new Exception("Clip did not select its track");
        view.HighlightTrack(3);
        view.SelectClips(false);
        if (view.SelectedTrack != 3 || view.PrimaryClip != null || view.SelectedClipCount != 0)
            throw new Exception("Manual track selection did not replace clip selection");
        Console.WriteLine("TIMELINE_TARGET_UNIT_OK");
    }

    /// <summary>Check header alignment after deleting a lane.</summary>
    internal void VerifyTrackAlignmentAfterRemoval()
    {
        var view = new TimelineView(project, _ => { }, new(), new(), new(), new(), new());
        var host = new Window
        {
            Width = 900, Height = 600, SizeToContent = SizeToContent.Manual, Content = view
        };
        if (TopLevel.GetTopLevel(this) is Window owner) host.Show(owner);
        else host.Show();
        try
        {
            var tracks = Enumerable.Range(0, 12).Select(i =>
            {
                ulong id = (ulong)(i + 1);
                var block = new TimelineBlock(id, $"layout-{id}", new(0, 1), new(10, 1), true);
                return new TimelineTrack(id, i % 2 == 0 ? TrackMedia.Video : TrackMedia.Audio,
                    i / 2, [block], false, false, false);
            }).ToArray();
            var remaining = tracks.Take(3).ToArray();

            // Read the vertical coordinate in a common space.
            static double Y(Control control, Visual relative) => control.TranslatePoint(default, relative)?.Y
                ?? throw new Exception("Timeline layout coordinate unavailable");
            double bodyTop = 0;
            // Compare lane and header positions.
            void Check(string stage, IReadOnlyList<TimelineTrack> rows)
            {
                host.UpdateLayout();
                host.UpdateLayout(); // Extent coercion can trigger a second arrangement.
                double offset = view.scroll.Offset.Y;
                double lanesTop = Y(view.lanes, host) + offset;
                double namesTop = Y(view.names, host) + offset;
                double rulerTop = Y(view.ruler, host);
                if (Math.Abs(lanesTop - bodyTop) > .01 || Math.Abs(namesTop - bodyTop) > .01)
                    throw new Exception($"Timeline body alignment {stage}: body={lanesTop}, headers={namesTop}, expected={bodyTop}");
                if (Math.Abs(rulerTop - bodyTop) > .01)
                    throw new Exception($"Timeline ruler alignment {stage}: ruler={rulerTop}, expected={bodyTop}");
                if (Math.Abs(Canvas.GetTop(view.names) + offset) > .01 ||
                    Math.Abs(Canvas.GetTop(view.ruler) - offset) > .01)
                    throw new Exception($"Timeline vertical offsets {stage}: offset={offset}");
                foreach (var track in rows)
                {
                    var header = view.GetVisualDescendants().OfType<StackPanel>().Single(p => Equals(p.Tag, track.Id));
                    var clip = view.GetVisualDescendants().OfType<Button>()
                        .Single(b => AutomationProperties.GetName(b) == $"layout-{track.Id}");
                    double headerTop = Y(header, host), clipTop = Y(clip, host);
                    if (Math.Abs(clipTop - headerTop - 1) > .01)
                        throw new Exception($"Timeline row alignment {stage}, track={track.Id}: header={headerTop}, clip={clipTop}");
                }
            }
            // Scroll both views through the timeline handler.
            void Scroll(double requested, string stage, IReadOnlyList<TimelineTrack> rows)
            {
                double maximum = Math.Max(0, view.scroll.Extent.Height - view.scroll.Viewport.Height);
                double offset = Math.Min(requested, maximum);
                if (offset <= 0) throw new Exception($"Timeline layout fixture has no vertical overflow at {stage}");
                view.scroll.Offset = new Vector(0, offset);
                Check(stage, rows);
            }

            view.Load(null, tracks, new(60, 1));
            host.UpdateLayout();
            bodyTop = Y(view.lanes, host);
            Check("initial", tracks);
            Scroll(108, "scrolled", tracks);

            var firstClip = view.clipButtons[1];
            var copied = tracks.Select(t => t with { Blocks = t.Blocks.Select(b => b with { }).ToArray() }).ToArray();
            view.Load(null, copied, new(60, 1));
            if (!ReferenceEquals(view.clipButtons[1], firstClip))
                throw new Exception("Equivalent timeline snapshot rebuilt clip controls");
            Check("reused rows", copied);
            var renamed = copied.ToArray();
            renamed[0] = copied[0] with { Blocks = [copied[0].Blocks[0] with { Name = "changed" }] };
            view.Load(null, renamed, new(60, 1));
            if (ReferenceEquals(view.clipButtons[1], firstClip) ||
                view.clipButtons[1].Content is not TextBlock { Text: "changed" })
                throw new Exception("Timeline retained a stale clip label");

            view.Load(null, remaining, new(60, 1));
            host.UpdateLayout();
            if (view.scroll.Extent.Height > view.scroll.Viewport.Height)
                throw new Exception("Timeline layout fixture still overflows after removal");
            Check("after removal", remaining);

            // Window-manager configure events are asynchronous on X11.
            // Constrain the actual view so the layout pass is deterministic.
            view.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            view.Height = 180;
            host.UpdateLayout();
            Scroll(54, "scrolled after resize", remaining);
            view.Height = double.NaN;
            view.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
            host.UpdateLayout();
            if (view.scroll.Offset.Y != 0) throw new Exception("Timeline retained vertical offset without overflow");
            Check("after resize", remaining);
            Console.WriteLine("TIMELINE_LAYOUT_OK");
        }
        finally
        {
            host.Close();
        }
    }
}
