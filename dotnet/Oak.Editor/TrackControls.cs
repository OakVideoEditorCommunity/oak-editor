using Oak.Application;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using Quercus;

internal sealed partial class TimelineView
{
    private readonly Dictionary<ulong, HashSet<ulong>> targetExclusions = [];
    private HashSet<ulong> excludedTargets = [];
    private HashSet<ulong> targets = [];
    internal event Action<ulong, TrackSwitch, bool>? SwitchTrack;

    /// <summary>Resolve the track containing a selected clip.</summary>
    internal static ulong? SelectionTrack(IEnumerable<TimelineTrack> tracks, ulong? clip) => clip is ulong id
        ? tracks.FirstOrDefault(track => track.Blocks.Any(block => block.Id == id))?.Id : null;

    /// <summary>Keep track exclusions separate for each sequence.</summary>
    private HashSet<ulong> ExclusionsFor(ulong sequence)
    {
        if (!targetExclusions.TryGetValue(sequence, out var set)) targetExclusions[sequence] = set = [];
        return set;
    }

    /// <summary>Derive command targets from default inclusion and exclusions.</summary>
    internal static HashSet<ulong> TargetTracks(IEnumerable<TimelineTrack> tracks, IReadOnlySet<ulong> excluded) =>
        tracks.Where(t => !excluded.Contains(t.Id)).Select(t => t.Id).ToHashSet();

    internal IReadOnlySet<ulong> Targets => targets;
    internal ulong? SelectedTrack { get; private set; }
    internal Func<TimelineTrack, ContextMenu>? TrackMenu;
    /// <summary>Reflect targeting on the track header.</summary>
    private void HighlightTrack(ulong id)
    {
        SelectedTrack = id;
        foreach (var row in names.Children.OfType<StackPanel>())
            row.Background = Equals(row.Tag, id) ? Panels.Selection : Brushes.Transparent;
    }
    /// <summary>Resolve the clips intersecting the split time on targeted tracks.</summary>
    internal IReadOnlySet<ulong> SplitSelection(Rational time)
    {
        var hits = EditorSession.TargetClips(snapshot, targets, time).ToHashSet();
        var result = snapshot.Where(t => t.Blocks.Any(b => hits.Contains(b.Id))).Select(t => t.Id).ToHashSet();
        long at = FrameTime.Count(time, rate);
        foreach (var track in snapshot.Where(t => t.Media == TrackMedia.Subtitle && targets.Contains(t.Id)))
            if (!CueLocked(track.Index) && captions!.Tracks[track.Index].Cues.Any(c => c.Start < at && at < c.End))
                result.Add(track.Id);
        return result;
    }

    /// <summary>Build switches for the track kind.</summary>
    private Control Header(TimelineTrack track, string name)
    {
        var row = new StackPanel
        {
            Tag = track.Id, ContextMenu = TrackMenu?.Invoke(track),
            Background = SelectedTrack == track.Id ? Panels.Selection : Brushes.Transparent,
            Width = 158, Height = RowHeight, Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(5, 0),
            Focusable = true
        };
        row.AddHandler(PointerPressedEvent, (_, e) =>
        {
            row.Focus();
            HighlightTrack(track.Id);
            if (track.Media == TrackMedia.Subtitle) CaptionTarget?.Invoke(track.Index);
            SelectClips(false);
        }, RoutingStrategies.Tunnel);
        if (track.Media == TrackMedia.Subtitle)
        {
            Add(name, Labels.Target, targets.Contains(track.Id), null);
            if (captions is { } data && track.Index < data.Tracks.Count)
            {
                var layer = data.Tracks[track.Index];
                Add("L", Labels.Lock, layer.Locked, TrackSwitch.Locked);
                Add("V", Labels.CaptionOutput, layer.Visible, TrackSwitch.Muted);
            }
            return row;
        }
        // Add a control to the track header.
        void Add(string text, string hint, bool state, TrackSwitch? control)
        {
            var button = new ToggleButton
            {
                Content = text, IsChecked = state, Width = control == null ? 42 : 31, Height = 26,
                Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Foreground = Panels.Text
            };
            AutomationProperties.SetName(button, $"{name} · {hint}");
            ToolTip.SetTip(button, hint);
            button.Click += (_, _) =>
            {
                HighlightTrack(track.Id);
                bool enabled = button.IsChecked == true;
                if (control is { } flag)
                {
                    // The next snapshot reflects a successful edit. Keep the old state on failure.
                    button.IsChecked = state;
                    if (track.Media == TrackMedia.Subtitle)
                    {
                        if (current is ulong sequence && captions is { } fresh && track.Index < fresh.Tracks.Count)
                        {
                            var layer = fresh.Tracks[track.Index];
                            EditCues?.Invoke(sequence, fresh, before => before.Configure(track.Index,
                                flag == TrackSwitch.Muted ? enabled : layer.Visible,
                                flag == TrackSwitch.Locked ? enabled : layer.Locked, layer.Anchor));
                        }
                        return;
                    }
                    SwitchTrack?.Invoke(track.Id, flag, flag == TrackSwitch.Muted && track.Media == TrackMedia.Video ? !enabled : enabled);
                }
                else if (enabled)
                {
                    excludedTargets.Remove(track.Id);
                    targets.Add(track.Id);
                }
                else
                {
                    excludedTargets.Add(track.Id);
                    targets.Remove(track.Id);
                }
            };
            row.Children.Add(button);
        }
        Add(name, Labels.Target, targets.Contains(track.Id), null);
        Add("L", Labels.Lock, track.Locked, TrackSwitch.Locked);
        if (track.Media == TrackMedia.Audio)
        {
            Add("M", Labels.Mute, track.Muted, TrackSwitch.Muted);
            Add("S", Labels.Solo, track.Solo, TrackSwitch.Solo);
        }
        else Add("V", Labels.VideoOutput, !track.Muted, TrackSwitch.Muted);
        return row;
    }
}

internal sealed partial class Workspace
{
    private Button addVideo = null!, addAudio = null!, split = null!;

    /// <summary>Register one timeline track.</summary>
    private void AddTrack(TrackMedia kind)
    {
        if (selected is { } seq) Change(() => document.AddTrack(seq.Id, kind));
    }

    /// <summary>Resolve lanes participating in a split.</summary>
    private void SplitTargets()
    {
        if (selected is not { } seq) return;
        long frame = transport.Active == sequenceViewer ? transport.ClockFrame : sequenceViewer.Position;
        var targets = timeline.SplitSelection(SequenceTime(seq, frame));
        if (targets.Count == 0)
        {
            status.Text = Labels.NothingToSplit;
            return;
        }
        Change(() => document.Split(seq.Id, targets, frame));
        sequenceViewer.Seek(frame);
    }
}
