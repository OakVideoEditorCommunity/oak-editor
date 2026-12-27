using Avalonia.Controls;
using Avalonia.Input;
using Quercus;

internal sealed partial class Workspace
{
    // A snapshot keeps cut cues alive even after their source track is removed.
    // Clipboard times use the source sequence's frame grid.
    private sealed record CaptionCopy(Captions Snapshot, (int Track, CaptionCue Cue)[] Items,
        Rational Rate, long? MediaStart, long? MediaEnd);
    private CaptionCopy? captionClipboard;

    /// <summary>Capture captions with the media clipboard selection.</summary>
    private void CopyWithCaptions(bool cut)
    {
        var seq = ActiveSequence;
        var snapshot = document.ReadCaptions(seq.Id);
        var cues = timeline.SelectedCues;
        var items = snapshot.Tracks.SelectMany((track, i) => track.Cues.Where(c => cues.Contains(c.Id))
            .Select(c => (i, c))).ToArray();
        if (items.Length != cues.Count) throw new InvalidOperationException(Labels.Select);
        var ids = timeline.Selection();
        long? start = null, end = null;
        if (ids.Length != 0)
        {
            var moving = document.PlanMove(seq.Id, ids).Moving;
            start = moving.Min(span => span.Start);
            end = moving.Max(span => span.End);
            document.CopyTimeline(seq.Id, ids);
        }
        captionClipboard = new(snapshot, items, seq.FrameRate, start, end);
        if (cut) Change(() => document.DeleteSelection(seq.Id, ids, cues.ToArray(), false));
    }

    /// <summary>Paste copied cues into the selected subtitle destination.</summary>
    private void PasteCaption(bool originalTime = false, bool insert = false)
    {
        if (captionClipboard is not { } clip) return;
        var seq = ActiveSequence;
        // Match Quercus paste_clip_layout: round offsets from the first
        // media clip, not absolute source timestamps independently.
        long anchor = clip.MediaStart ?? clip.Items.Min(item => item.Cue.Start);
        long targetAnchor = Captions.ConvertFrame(anchor, clip.Rate, seq.FrameRate);
        // Convert selected title clips to timed captions.
        long Convert(long frame) => checked(targetAnchor + Math.Sign(frame - anchor) *
            Captions.ConvertFrame(Math.Abs(frame - anchor), clip.Rate, seq.FrameRate));
        var before = document.ReadCaptions(seq.Id);
        var placements = new List<(Guid, int, long, long)>();
        long first = Convert(clip.Items.Min(item => item.Cue.Start));
        if (clip.MediaStart is long media) first = Math.Min(first, Convert(media));
        long shift = originalTime ? 0 : sequenceViewer.Position - first;
        // Single-track copies target the dropdown. Multi-track copies retain
        // their lane numbers, including gaps between subtitle tracks.
        bool retarget = clip.MediaStart == null && clip.Items.All(item => item.Track == clip.Items[0].Track);
        foreach (var (track, cue) in clip.Items)
        {
            int index = retarget ? captionTrack.SelectedIndex : track;
            if ((uint)index >= before.Tracks.Count || retarget && before.Tracks[index].Id != captionTrackId)
                throw new InvalidOperationException(Labels.AddCaptionTrack);
            long cueStart = checked(Convert(cue.Start) + shift);
            long cueEnd = checked(Convert(cue.End) + shift);
            placements.Add((cue.Id, index, cueStart, Math.Max(checked(cueStart + 1), cueEnd)));
        }
        var destination = before;
        if (insert)
        {
            long start = clip.MediaStart is long insertStart ? Convert(insertStart) : first;
            long end = clip.MediaEnd is long mediaEnd ? Convert(mediaEnd) : Convert(clip.Items.Max(item => item.Cue.End));
            destination = before.InsertRange(checked(start + shift), Math.Max(1, checked(end - start)));
        }
        var after = destination.PasteCues(clip.Snapshot, placements);
        if (clip.MediaStart is long origin)
        {
            long frame = checked(Convert(origin) + shift);
            Change(() => document.PasteWithCaptions(seq.Id, frame, insert, before, after, timeline.SelectedTrack));
        }
        else Change(() => document.ReplaceCaptions(seq.Id, before, after));
    }

    /// <summary>Navigate to the adjacent caption boundary.</summary>
    private void JumpCaption(bool next)
    {
        var cues = document.ReadCaptions(ActiveSequence.Id).Tracks.ElementAtOrDefault(captionTrack.SelectedIndex)?.Cues;
        long frame = sequenceViewer.Position;
        var cue = next ? cues?.FirstOrDefault(c => c.Start > frame) : cues?.LastOrDefault(c => c.Start < frame);
        if (cue != null) sequenceViewer.Seek(cue.Start);
    }

    /// <summary>Offer actions for the current cue selection.</summary>
    private ContextMenu CueMenu(Guid id) => new() { Items =
    {
        Item(Labels.Translate("ui.CaptionCommands.edit_caption", "Edit caption"), () => OpenCaption(id), "Enter"),
        Item(Labels.Translate("ui.CaptionCommands.cut", "Cut"), () => CopySelection(true), "Ctrl+X"),
        Item(Labels.Translate("ui.CaptionCommands.copy", "Copy"), () => CopySelection(false), "Ctrl+C"),
        Item(Labels.Translate("ui.CaptionCommands.paste", "Paste"), () => PasteSelection(false), "Ctrl+V"),
        SelectEarlier(), SelectLater(),
        Item(Labels.DeleteCaption, () => timeline.DeleteSelection(false), "Delete")
    } };

    /// <summary>Handle caption editing shortcuts in the subtitle context.</summary>
    private bool CaptionKey(KeyEventArgs e)
    {
        const KeyModifiers ctrl = KeyModifiers.Control;
        bool inForm = captionInput.IsKeyboardFocusWithin || captionTiming.IsKeyboardFocusWithin ||
            cueEditor.IsKeyboardFocusWithin || captionTrack.IsKeyboardFocusWithin;
        if (inForm && e.Key == Key.Enter && e.KeyModifiers == ctrl)
        {
            Try(SubmitCaptionForm);
            return true;
        }
        if (e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox) return false;
        switch (e.KeyModifiers, e.Key)
        {
            case (ctrl | KeyModifiers.Shift, Key.C): Try(StartCaption); break;
            case (ctrl | KeyModifiers.Alt, Key.C): Try(AddCaptionTrack); break;
            case (KeyModifiers.Alt, Key.Up or Key.Down): Try(() => JumpCaption(e.Key == Key.Down)); break;
            case (KeyModifiers.None, Key.Enter) when timeline.IsKeyboardFocusWithin && timeline.SelectedCue is { } id:
                Try(() => OpenCaption(id)); break;
            case (ctrl | KeyModifiers.Alt, Key.V) when captionClipboard != null: Try(() => PasteCaption(true)); break;
            case (ctrl, Key.V) when captionClipboard != null && inForm: Try(() => PasteCaption()); break;
            default: return false;
        }
        return true;
    }
}
