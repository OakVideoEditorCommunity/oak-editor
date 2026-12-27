using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Quercus;

internal sealed partial class Workspace
{
    // The preview is the actual document committed on acceptance. A second
    // parse would generate different cue IDs and could disagree with the UI.
    /// <summary>Choose subtitle import settings and destination.</summary>
    private async Task<(Captions Document, string[] Warnings)?> ImportDialog(
        Sequence seq, Captions before, byte[] bytes, string extension, long frame,
        CancellationToken cancellation)
    {
        var candidates = before.Tracks.Select((track, index) => (track, index))
            .Where(x => !x.track.Locked).ToArray();
        var destination = new ComboBox { ItemsSource = candidates.Select(x =>
            $"S{x.index + 1} · {x.track.Name} ({x.track.Language})").Prepend(Labels.NewCaptionLane).ToArray(),
            SelectedIndex = 0 };
        var language = new TextBox { Text = "und", Width = 115 };
        var offset = new CheckBox { Content = $"{Labels.CaptionOffset} (+{frame})" };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var rows = new ListBox { Height = 174 };
        var accept = new Button { IsEnabled = false, Content = Labels.Apply, IsDefault = true };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true };
        var dialog = new Oak.Views.SubtitleImportView { DataContext = new Oak.Views.DialogHeading(Labels.ImportCaptions) };
        dialog.Fields.Children.Insert(0, destination);
        dialog.Fields.Children.Insert(1, Field(Labels.CaptionLanguage, language));
        dialog.Fields.Children.Insert(2, offset);
        dialog.Fields.Children.Insert(3, summary);
        dialog.Fields.Children.Insert(4, rows);
        dialog.Fields.Children.Insert(5, Row(accept, cancel));
        var existing = before.Tracks.SelectMany(t => t.Cues).Select(c => c.Id).ToHashSet();
        (Captions Document, string[] Warnings)? preview = null;
        // Present the parsed cues for review.
        void Present((Captions Document, string[] Warnings) plan)
        {
            var added = plan.Document.Tracks.SelectMany((track, i) => track.Cues
                .Where(c => !existing.Contains(c.Id)).Select(c => (Track: i + 1, Cue: c)))
                .OrderBy(x => x.Cue.Start).ToArray();
            rows.ItemsSource = added.Select(x => $"S{x.Track}  [{x.Cue.Start}, {x.Cue.End})  {x.Cue.Text}").ToArray();
            int extra = plan.Document.Tracks.Count - before.Tracks.Count - (destination.SelectedIndex == 0 ? 1 : 0);
            long first = added[0].Cue.Start, end = added.Max(x => x.Cue.End);
            summary.Text = $"{Labels.CueLabel} × {added.Length}   [{first}, {end})   {Labels.SpillLabel} +{extra}" +
                "\n" + string.Join("\n", plan.Warnings);
            preview = plan;
            accept.IsEnabled = true;
        }

        // Coalesce edits and serialize native scans. Discard stale results,
        // including errors, when the user changes the target mid-parse.
        int version = 0;
        bool busy = false, closed = false;
        // Refresh the preview after an import option changes.
        async void RefreshPreview()
        {
            if (closed) return;
            version++;
            preview = null;
            rows.ItemsSource = null;
            accept.IsEnabled = false;
            language.IsEnabled = destination.SelectedIndex == 0;
            summary.Text = "…";
            if (busy) return;
            busy = true;
            try
            {
                while (!closed && !cancellation.IsCancellationRequested)
                {
                    int request = version;
                    await Task.Delay(150);
                    if (closed || request != version) continue;
                    int index = destination.SelectedIndex;
                    if (index < 0) return;
                    var tag = language.Text?.Trim() ?? "";
                    int target = index == 0 ? -1 : candidates[index - 1].index;
                    long shift = offset.IsChecked == true ? frame : 0;
                    try
                    {
                        var plan = await Task.Run(() => before.PreviewSubtitles(bytes, extension, seq.FrameRate,
                            target, tag, shift), cancellation);
                        if (closed || request != version) continue;
                        Present(plan);
                    }
                    catch (Exception error)
                    {
                        if (closed || request != version) continue;
                        summary.Text = error.Message;
                    }
                    return;
                }
            }
            finally { busy = false; }
        }
        dialog.Opened += (_, _) => RefreshPreview();
        destination.SelectionChanged += (_, _) => RefreshPreview();
        language.TextChanged += (_, _) => RefreshPreview();
        offset.IsCheckedChanged += (_, _) => RefreshPreview();
        dialog.Closed += (_, _) => closed = true;
        accept.Click += (_, _) => { if (accept.IsEnabled) dialog.Close(true); };
        cancel.Click += (_, _) => dialog.Close(false);
        using var registration = cancellation.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (!closed) dialog.Close(false);
        }));
        return await dialog.ShowDialog<bool>(this) ? preview : null;
    }
}
