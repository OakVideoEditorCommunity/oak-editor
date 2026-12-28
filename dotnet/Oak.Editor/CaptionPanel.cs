using Oak.Application;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private Panels right = null!;
    private readonly MenuItem exportSubtitleMenu = new() { Header = Labels.ExportCaptions, IsEnabled = false };
    private Button addCaptionTrack = null!;
    private Button importCaptions = null!;
    private Button speechCaptions = null!;
    private readonly StackPanel captionRows = new() { Spacing = 12 };
    private readonly ComboBox captionTrack = new() { Name = "captionTrack", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
    private readonly TextBox captionText = new() { AcceptsReturn = true, MinHeight = 72, TextWrapping = TextWrapping.Wrap };
    private Control captionInput = null!;
    private CaptionTiming captionTiming = null!;
    private CaptionField captionStart => captionTiming.Start;
    private CaptionField captionLength => captionTiming.Duration;
    private (ulong Id, Rational Rate)? captionSequence;
    private Guid? captionTrackId;
    private readonly Dictionary<Guid, Button> captionInsertButtons = [];
    private Button? captionSubmit;

    private readonly StackPanel cueEditor = new() { Spacing = 4 };
    private TextBox cueText = null!;
    private CaptionTiming cueTiming = null!;
    private CaptionField cueStart => cueTiming.Start;
    private CaptionField cueLength => cueTiming.Duration;

    private CaptionCue? originalCue;
    private Captions? originalCueCaptions;
    private Guid originalCueTrackId;
    private Button? captionUpdateButton;

    // Resolve the overlap and the move in one immutable snapshot, so undo
    // also restores every cue shortened or split by the edit.
    /// <summary>Apply a caption snapshot change through the document revision boundary.</summary>
    private void EditCues(ulong sequence, Captions before, Func<Captions, Captions> edit) => Try(() =>
    {
        if (selected?.Id != sequence) throw new InvalidOperationException(Labels.Select);
        Change(() => document.ReplaceCaptions(sequence, before, edit(before)));
    });

    /// <summary>Commit pending cue input before navigating away.</summary>
    private void EnsureCueApplied()
    {
        if (originalCue is { } cue && (cueText.Text != cue.Text || cueStart.Text != cue.Start.ToString() ||
            cueLength.Text != (cue.End - cue.Start).ToString() || captionTrackId != originalCueTrackId))
        {
            right.Select(2);
            cueText.BringIntoView();
            throw new InvalidOperationException(Labels.PendingCue);
        }
    }

    /// <summary>Leave the cue editor and clear its active target.</summary>
    private void CloseCue()
    {
        originalCue = null;
        originalCueCaptions = null;
        originalCueTrackId = Guid.Empty;
        captionUpdateButton = null;
        captionSubmit = null;
        captionInput.IsVisible = captionTiming.IsVisible = true;
        foreach (var insert in captionInsertButtons.Values) insert.IsVisible = true;
        FilterEffects();
        cueEditor.Children.Clear();
        SelectCaptionTrack();
    }

    /// <summary>Choose the destination track for the shared caption form.</summary>
    private void SelectCaptionTrack()
    {
        if (captionTrack.SelectedItem is not ComboBoxItem { Tag: Guid id })
        {
            foreach (var row in captionRows.Children) row.IsVisible = false;
            captionSubmit = null;
            return;
        }
        captionTrackId = id;
        foreach (var row in captionRows.Children) row.IsVisible = row.Tag is Guid trackId && trackId == id;
        if (originalCue != null)
        {
            if (originalCueCaptions is { } captions && captionUpdateButton is { } update)
            {
                int index = Enumerable.Range(0, captions.Tracks.Count).FirstOrDefault(i => captions.Tracks[i].Id == id, -1);
                update.IsEnabled = index >= 0 && !captions.Tracks[index].Locked;
            }
            captionSubmit = captionUpdateButton;
            return;
        }
        captionSubmit = captionInsertButtons.GetValueOrDefault(id);
    }

    /// <summary>Route the form to insertion or revision of the active cue.</summary>
    private void SubmitCaptionForm()
    {
        if (captionSubmit is not { IsEnabled: true, IsVisible: true } submit ||
            (originalCue != null && !cueEditor.IsEnabled)) return;
        submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>Populate the editor with one cue’s timing and text.</summary>
    private void OpenCaption(Guid id)
    {
        if (selected is not { } seq) return;
        EnsureCueApplied();
        var before = document.ReadCaptions(seq.Id);
        int index = Enumerable.Range(0, before.Tracks.Count).Single(i => before.Tracks[i].Cues.Any(c => c.Id == id));
        var track = before.Tracks[index];
        var cue = track.Cues.Single(c => c.Id == id);
        right.Select(2);
        CloseCue();
        originalCue = cue;
        originalCueCaptions = before;
        originalCueTrackId = track.Id;
        captionTrackId = track.Id;
        captionInput.IsVisible = captionTiming.IsVisible = false;
        foreach (var insert in captionInsertButtons.Values) insert.IsVisible = false;
        captionTrack.SelectedIndex = index;
        cueEditor.IsEnabled = !track.Locked;
        FilterEffects();
        cueText = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        cueTiming = new(() => sequenceViewer.Position, "cue");
        cueTiming.Reset(seq.FrameRate);
        cueText.Text = cue.Text;
        cueStart.Text = cue.Start.ToString();
        cueLength.Text = (cue.End - cue.Start).ToString();
        // Apply the current cue fields against their captured snapshot.
        void Commit(Captions next, bool updating = false)
        {
            if (selected?.Id != seq.Id) throw new InvalidOperationException(Labels.Select);
            Change(() => document.ReplaceCaptions(seq.Id, before, next), fromCue: updating);
        }
        var update = ActionButton(Labels.UpdateCaption, () =>
        {
            var (start, end, text) = CaptionInput(seq, cueStart, cueLength, cueText);
            int target = captionTrackId is { } trackId
                ? Enumerable.Range(0, before.Tracks.Count).FirstOrDefault(i => before.Tracks[i].Id == trackId, -1) : -1;
            if (target < 0) throw new InvalidOperationException(Labels.Select);
            var timed = start == cue.Start && end == cue.End && target == index ? before : before.OverwriteCue(id, target, start, end);
            Commit(text == cue.Text ? timed : timed.Revise(target, id, start, end, text), true);
            sequenceViewer.Seek(start);
        });
        ToolTip.SetTip(update, "Ctrl+Enter");
        update.Background = Panels.Primary;
        update.Foreground = Panels.PrimaryText;
        update.FontWeight = FontWeight.SemiBold;
        update.MinHeight = 38;
        update.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        update.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        captionUpdateButton = update;
        var delete = ActionButton(Labels.DeleteCaption, () => Commit(before.Remove(index, id)));
        cueEditor.Children.Add(Field(Labels.Captions, cueText));
        cueEditor.Children.Add(cueTiming);
        cueEditor.Children.Add(StyleButton(seq, before, index, id));
        cueEditor.Children.Add(update);
        cueEditor.Children.Add(Row(delete, ActionButton(Labels.Discard, CloseCue)));
        SelectCaptionTrack();
        cueText.BringIntoView();
        cueText.Focus();
    }

    /// <summary>Build the shared input for adding and editing cues.</summary>
    private static (long Start, long End, string Text) CaptionInput(Sequence seq, CaptionField first, CaptionField duration, TextBox value)
    {
        if (!long.TryParse(first.Text, out long start) || start < 0 ||
            !long.TryParse(duration.Text, out long length) || length <= 0 ||
            start > int.MaxValue - length ||
            (Int128)(start + length) * seq.FrameRate.Denominator * 48000 > (Int128)long.MaxValue * seq.FrameRate.Numerator ||
            string.IsNullOrWhiteSpace(value.Text) || value.Text.Contains('\0'))
            throw new ArgumentException(Labels.InvalidCaption);
        return (start, start + length, value.Text);
    }

    /// <summary>Assemble subtitle track controls and the shared editing form.</summary>
    private Control BuildCaptions()
    {
        captionTiming = new(() => sequenceViewer.Position, "caption");
        captionInput = Field(Labels.Captions, captionText);
        captionTrack.SelectionChanged += (_, _) => SelectCaptionTrack();
        // Multiline editors consume Enter before the window's bubble handler.
        // Capture only the explicit submit gesture within the caption form.
        foreach (var field in new Control[] { captionInput, captionTiming, cueEditor })
            field.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Avalonia.Input.Key.Enter || e.KeyModifiers != Avalonia.Input.KeyModifiers.Control || picking) return;
                e.Handled = true;
                Try(SubmitCaptionForm);
            }, RoutingStrategies.Tunnel);
        addCaptionTrack = ActionButton(Labels.AddCaptionTrack, AddCaptionTrack);
        importCaptions = ActionButton(Labels.ImportCaptions, () => Pick(Operation.ImportCaptions));
        speechCaptions = ActionButton(Labels.Translate("ui.CaptionPanel.speech_transcription", "Speech transcription…"), SpeechDialog);
        speechCaptions.Tag = "speech-captions";
        return ListPanel(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                importCaptions,
                speechCaptions,
                Field(Labels.Translate("captions.targetTrack", Local("目标字幕轨", "Target caption track")), captionTrack),
                cueEditor,
                captionInput,
                captionTiming,
                captionRows
            }
        });
    }

    /// <summary>Create a subtitle track for the active sequence.</summary>
    private void AddCaptionTrack()
    {
        if (selected is not { } seq) return;
        var before = document.ReadCaptions(seq.Id);
        int number = before.Tracks.Count + 1;
        var after = before.AddTrack($"{Labels.Captions} {number}", anchor: number == 2 ? 1 : 7);
        int targetIndex = after.Tracks.Count - 1;
        Change(() => document.ReplaceCaptions(seq.Id, before, after));
        captionTrack.SelectedIndex = targetIndex;
        right.Select(2);
    }

    private sealed record LayoutDraft(int Anchor, int Alignment, string[] Fields);
    private readonly Dictionary<Guid, Func<LayoutDraft?>> layoutReaders = [];

    /// <summary>Apply pending layout edits before replacing the inspector state.</summary>
    private void EnsureLayoutApplied()
    {
        var pending = layoutReaders.FirstOrDefault(pair => pair.Value() != null);
        if (pending.Value == null) return;
        captionTrack.SelectedItem = captionTrack.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, pending.Key));
        right.Select(2);
        throw new InvalidOperationException(Labels.PendingLayout);
    }

    /// <summary>Refresh the subtitle panel from the selected sequence.</summary>
    private void FillCaptions(Sequence? sequence, Captions? captions)
    {
        exportSubtitleMenu.Items.Clear();
        exportSubtitleMenu.IsEnabled = false;
        importCaptions.IsEnabled = addCaptionTrack.IsEnabled = speechCaptions.IsEnabled = sequence.HasValue;
        Guid? selectedId = captionTrackId;
        CloseCue();
        var pending = layoutReaders.ToDictionary(p => p.Key, p => p.Value());
        layoutReaders.Clear();
        captionRows.Children.Clear();
        captionTrack.Items.Clear();
        captionInsertButtons.Clear();
        if (sequence is not { } seq || captions == null)
        {
            captionSequence = null;
            captionTrackId = null;
            captionTrack.IsEnabled = false;
            return;
        }
        if (captionSequence is not { } previous || previous.Id != seq.Id || !previous.Rate.Equals(seq.FrameRate))
        {
            captionSequence = (seq.Id, seq.FrameRate);
            captionTiming.Reset(seq.FrameRate);
        }
        captionTrack.IsEnabled = captions.Tracks.Count > 0;
        if (captions.Tracks.Count == 0) { captionTrackId = null; return; }
        for (int i = 0; i < captions.Tracks.Count; i++)
        {
            int index = i;
            var track = captions.Tracks[i];
            // Reject a layout edit if a different sequence became active.
            void Commit(Captions next)
            {
                if (selected?.Id != seq.Id) throw new InvalidOperationException(Labels.Select);
                Change(() => document.ReplaceCaptions(seq.Id, captions, next));
            }
            var visible = ActionButton(track.Visible ? Labels.Hide : Labels.Show,
                () => Commit(captions.Configure(index, !track.Visible, track.Locked, track.Anchor)));
            var toggleLock = ActionButton(track.Locked ? Labels.Unlock : Labels.Lock,
                () => Commit(captions.Configure(index, track.Visible, !track.Locked, track.Anchor)));
            var anchor = new ComboBox { ItemsSource = Labels.Anchors, SelectedIndex = track.Anchor, IsEnabled = !track.Locked };
            Avalonia.Automation.AutomationProperties.SetName(anchor, Labels.Anchor);
            var position = captions.Layout(index);
            var alignment = new ComboBox { ItemsSource = Labels.Alignment, SelectedIndex = position.Alignment };
            var fields = Labels.LayoutFields;
            var values = new[] { position.X, position.Y, position.Width, position.MarginX, position.MarginY };
            var boxes = values.Select((v, n) =>
            {
                var box = new TextBox { Width = 110, Text = v.ToString("R", CultureInfo.InvariantCulture), Tag = fields[n] };
                Avalonia.Automation.AutomationProperties.SetName(box, fields[n]);
                ToolTip.SetTip(box, n < 2 ? "−1 … 1" : n == 2 ? "0 < w ≤ 1" : "0 ≤ m < 0.5");
                return box;
            }).ToArray();
            double Read(int n) => double.Parse(boxes[n].Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
            var details = new Expander
            {
                Header = Labels.LayoutDetails, IsEnabled = !track.Locked,
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        Row(Field(fields[0], boxes[0]), Field(fields[1], boxes[1])),
                        PositionControls("caption", Labels.Anchor, track.Locked, axis =>
                        {
                            // Caption anchors are a row-major 3×3 grid. Keep the
                            // other axis and text justification in the same draft.
                            int a = anchor.SelectedIndex;
                            if (a < 0) return;
                            anchor.SelectedIndex = axis == 0 ? a / 3 * 3 + 1 : 3 + a % 3;
                            boxes[axis].Text = "0";
                        }, unit =>
                        {
                            int a = anchor.SelectedIndex;
                            if (a < 0 || !anchor.IsEffectivelyVisible || selected?.Id != seq.Id) return;
                            double Origin(int slot, int margin) => slot switch
                            {
                                0 => Read(margin),
                                1 => .5,
                                _ => 1-Read(margin)
                            };
                            double x = unit.X-Origin(a%3,3), y = unit.Y-Origin(a/3,4);
                            boxes[0].Text = x.ToString("0.######",CultureInfo.InvariantCulture);
                            boxes[1].Text = y.ToString("0.######",CultureInfo.InvariantCulture);
                        }),
                        Row(Field(fields[2], boxes[2]), alignment),
                        Row(Field(fields[3], boxes[3]), Field(fields[4], boxes[4]))
                    }
                }
            };
            var defaults = boxes.Select(b => b.Text ?? "").ToArray();
            // Restore alignment and position controls from the selected track.
            void Populate(int a, int align, string[] inputs)
            {
                anchor.SelectedIndex = a;
                alignment.SelectedIndex = align;
                for (int n = 0; n < boxes.Length; n++) boxes[n].Text = inputs[n];
            }
            if (pending.GetValueOrDefault(track.Id) is { } draft)
            {
                Populate(draft.Anchor, draft.Alignment, draft.Fields);
                details.IsExpanded = true;
            }
            layoutReaders[track.Id] = () =>
            {
                var inputs = boxes.Select(b => b.Text ?? "").ToArray();
                return anchor.SelectedIndex == track.Anchor && alignment.SelectedIndex == position.Alignment &&
                    defaults.SequenceEqual(inputs) ? null : new(anchor.SelectedIndex, alignment.SelectedIndex, inputs);
            };
            var discard = ActionButton(Labels.Discard, () => Populate(track.Anchor, position.Alignment, defaults));
            var move = ActionButton(Labels.ApplyPosition, () =>
            {
                // Parse a layout component using the editor’s numeric conventions.
                var next = captions.Position(index, anchor.SelectedIndex,
                    new(alignment.SelectedIndex, Read(0), Read(1), Read(2), Read(3), Read(4)));
                if (selected?.Id != seq.Id) throw new InvalidOperationException(Labels.Select);
                Change(() =>
                {
                    document.ReplaceCaptions(seq.Id, captions, next);
                    layoutReaders.Remove(track.Id);
                }, fromLayout: true);
            });
            var insert = ActionButton(Labels.InsertCaption, () =>
            {
                var (start, end, text) = CaptionInput(seq, captionStart, captionLength, captionText);
                Commit(captions.OverwriteInsert(index, start, end, text));
                sequenceViewer.Seek(start);
                if (captionTiming.Custom.IsChecked == true) captionStart.Populate(end);
                captionText.Clear();
            });
            ToolTip.SetTip(insert, "Ctrl+Enter");
            insert.Background = Panels.Primary;
            insert.Foreground = Panels.PrimaryText;
            insert.FontWeight = FontWeight.SemiBold;
            insert.MinHeight = 38;
            insert.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            insert.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            insert.IsEnabled = move.IsEnabled = !track.Locked;
            captionInsertButtons[track.Id] = insert;
            var export = ActionButton(Labels.ExportCaptions, () => Pick(Operation.ExportCaptions, track.Id), Labels.SubtitleExport);
            export.IsEnabled = track.Cues.Count > 0;
            var entry = Item($"S{i + 1}  ·  {track.Name}", () => Pick(Operation.ExportCaptions, track.Id));
            entry.IsEnabled = export.IsEnabled;
            exportSubtitleMenu.Items.Add(entry);
            exportSubtitleMenu.IsEnabled |= entry.IsEnabled;
            var detach = ActionButton($"{Labels.DetachStyle}  {captions.StyleLink(index)}",
                () => Commit(captions.DetachStyle(index)), Labels.DetachStyle);
            detach.IsVisible = captions.StyleLink(index) != null;
            detach.IsEnabled = !track.Locked;
            captionRows.Children.Add(new StackPanel
            {
                Tag = track.Id,
                IsVisible = false,
                Spacing = 5,
                Children =
                {
                    insert, Row(visible, toggleLock), details, Row(anchor, move), Row(StyleButton(seq, captions, index, null), discard), detach, export
                }
            });
            captionTrack.Items.Add(new ComboBoxItem { Content = $"S{i + 1}  ·  {track.Name}" + (track.Language is "" or "und" ? "" : $"  ·  {track.Language}"), Tag = track.Id });
        }
        int selectedIndex = captions.Tracks.TakeWhile(t => t.Id != selectedId).Count();
        if (selectedIndex == captions.Tracks.Count) selectedIndex = 0;
        captionTrack.SelectedIndex = selectedIndex;
        SelectCaptionTrack();
    }

    /// <summary>Transfer caption data with an optional approved replacement.</summary>
    private async Task TransferCaptions(string path, Guid? trackId, ExportReplacement? replacement)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        copying = cancel;
        try { await TransferCaptions(path, trackId, cancel, replacement); }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        finally { copying = null; }
    }

    /// <summary>Carry out the selected subtitle transfer under cancellation.</summary>
    private async Task TransferCaptions(string path, Guid? trackId, CancellationTokenSource request, ExportReplacement? replacement)
    {
        var cancellation = request.Token;
        var seq = selected ?? throw new InvalidOperationException(Labels.Select);
        var before = document.ReadCaptions(seq.Id);
        var extension = SubtitleFiles.Extension(path);
        if (trackId.HasValue)
        {
            int index = Enumerable.Range(0, before.Tracks.Count).Single(i => before.Tracks[i].Id == trackId);
            await Task.Run(() => SubtitleFiles.WriteNew(path, before.SerializeSubtitles(index, extension, seq), cancellation, replacement), cancellation);
            status.Text = $"{Labels.ExportCaptions} · {path}";
            return;
        }
        transport.Stop();
        long frame = sequenceViewer.Position, revision = document.Revision;
        var data = await Task.Run(() => SubtitleFiles.Read(path), cancellation).WaitAsync(cancellation);
        // The timeout protects I/O, not the time spent reading the preview.
        request.CancelAfter(Timeout.InfiniteTimeSpan);
        cancellation.ThrowIfCancellationRequested();
        if (selected?.Id != seq.Id || revision != document.Revision) throw new InvalidOperationException(Labels.Select);
        var plan = await ImportDialog(seq, before, data, extension, frame, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (plan == null) { status.Text = Labels.Cancelled; return; }
        if (selected?.Id != seq.Id || revision != document.Revision) throw new InvalidOperationException(Labels.Select);
        Change(() => document.ReplaceCaptions(seq.Id, before, plan.Value.Document));
        right.Select(2);
        var warnings = plan.Value.Warnings;
        status.Text = warnings.Length == 0 ? $"{Labels.ImportCaptions} · {path}" : string.Join(" · ", warnings);
    }
}
