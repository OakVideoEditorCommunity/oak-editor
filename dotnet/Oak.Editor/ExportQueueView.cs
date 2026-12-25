using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private Window? queueWindow;
    private Action<ExportJob?>? refreshQueueWindow;

    // The window observes jobs owned by the workspace. Closing it never cancels a render.
    private void UpdateExportQueue() => refreshQueueWindow?.Invoke(null);

    private static string QueueStateText(ExportState state) => state switch
    {
        ExportState.Waiting => Labels.Translate("ui.ExportQueueView.queued", "Queued"),
        ExportState.Running => Labels.Translate("ui.ExportQueueView.exporting", "Exporting"),
        ExportState.Stopping => Labels.Translate("ui.ExportQueueView.stopping", "Stopping"),
        ExportState.Completed => Labels.Translate("ui.ExportQueueView.completed", "Completed"),
        ExportState.Cancelled => Labels.Translate("ui.ExportQueueView.cancelled", "Cancelled"),
        ExportState.Failed => Labels.Translate("ui.ExportQueueView.failed", "Failed"),
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    private static void DescribeExport(PropertyDetails panel, ExportJob job)
    {
        static string Seconds(Rational time) => $"{(decimal)time.Numerator / time.Denominator:0.###} s";
        static string Date(DateTime when) => when.ToLocalTime().ToString("G");

        panel.Children.Clear();
        panel.Entry(Path.GetFileName(job.Path));
        panel.Detail(Labels.Translate("ui.ExportQueueView.location", "Location"), Path.GetDirectoryName(job.Path) ?? job.Path);
        if (!string.IsNullOrWhiteSpace(job.Error))
            panel.Detail(Labels.Translate("ui.ExportQueueView.error", "Error"), job.Error);
        panel.Section(Labels.Translate("ui.ExportQueueView.source", "Source"));
        panel.Detail(Labels.Translate("ui.ExportQueueView.sequence", "Sequence"), job.SequenceName);
        panel.Detail(Labels.Translate("ui.ExportDialogs.range", "Range"), job.Settings.Range is { } range
            ? $"{Seconds(range.Start)} – {Seconds(range.End)}"
            : Labels.Translate("ui.ExportDialogs.entire_sequence", "Entire sequence"));
        panel.Detail(Labels.Translate("ui.ExportQueueView.duration", "Duration"), Seconds(job.Duration));
        panel.Section(Labels.Translate("ui.ExportQueueView.output_settings", "Output settings"));
        if (job.Preset is not (ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a))
        {
            string video = job.Preset switch
            {
                ExportPreset.H264 => "H.264 · MP4",
                ExportPreset.H264Mkv => "H.264 · Matroska",
                ExportPreset.Hevc => "HEVC · MP4",
                _ => "ProRes 422 · MOV"
            };
            panel.Detail(Labels.Translate("ui.AssistantSetup.video", "Video"), video);
            panel.Detail(Labels.Translate("ui.ExportQueueView.picture", "Picture"), job.VideoInfo);
            if (job.Preset is ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc)
            {
                var quality = job.Quality ?? new VideoQuality(VideoQualityMode.Crf, 18);
                panel.Detail(Labels.Translate("ui.ExportQueueView.quality", "Quality"), quality.Mode switch
                {
                    VideoQualityMode.Crf => $"CRF {quality.Value}",
                    VideoQualityMode.Cqp => $"CQP {quality.Value}",
                    VideoQualityMode.Megabits => $"{quality.Value} Mb/s",
                    _ => $"{quality.Value} MiB"
                });
            }
            panel.Detail(Labels.Translate("ui.ExportDialogs.captions", "Captions"), job.Captions
                ? Labels.Translate("ui.ExportDialogs.burn_visible_captions", "Burn visible captions") : Labels.Translate("ui.AssistantPanel.off", "Off"));
        }
        var audio = job.Preset switch
        {
            ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc or ExportPreset.M4a =>
                $"AAC · {job.Settings.AacKbps} kb/s",
            ExportPreset.Wave => "PCM · WAV",
            ExportPreset.Flac => "FLAC",
            _ => "PCM"
        };
        panel.Detail(Labels.Translate("ui.ExportDialogs.audio", "Audio"), job.Settings.IncludeAudio
            ? $"{audio} · 48 kHz · {Labels.Translate("ui.ChannelDialog.stereo", "Stereo")}" : Labels.Translate("ui.AssistantPanel.off", "Off"));
        panel.Section(Labels.Translate("ui.ExportQueueView.job_history", "Job history"));
        panel.Detail(Labels.Translate("ui.ExportQueueView.queued2", "Queued"), Date(job.Created));
        if (job.Started is { } start) panel.Detail(Labels.Translate("ui.ExportQueueView.started", "Started"), Date(start));
        if (job.Finished is { } end) panel.Detail(Labels.Translate("ui.ExportQueueView.finished", "Finished"), Date(end));
    }

    private void ShowExportQueue(ExportJob? selected = null)
    {
        if (queueWindow is { } existing)
        {
            refreshQueueWindow?.Invoke(selected);
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var window = new Window
        {
            Title = Labels.Translate("ui.ExportQueueView.export_queue", "Export queue"), Tag = "export-queue-window",
            Background = Panels.Surface, Width = 960, Height = 660, MinWidth = 680, MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var list = new ListBox { Tag = "export-queue-list", Background = App.Defaults.Light ? Brushes.White : Panels.Header, BorderThickness = new Thickness(0) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, window.Title);
        var summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
        var start = ActionButton(Labels.Translate("ui.ExportQueueView.start_queue", "Start queue"), StartQueue);
        start.Tag = "export-queue-start";
        start.Classes.Add("accent");
        var top = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(start, Dock.Right);
        top.Children.Add(start);
        top.Children.Add(summary);

        var details = new PropertyDetails { Tag = "export-queue-details" };
        var scroll = new ScrollViewer { Content = details, Margin = new Thickness(0, 12) };
        var stateLabel = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold };
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 5, Tag = "export-queue-progress" };
        AutomationProperties.SetName(bar, Labels.Translate("ui.ExportQueueView.export_progress", "Export progress"));
        var header = new StackPanel { Spacing = 10, Children = { stateLabel, bar } };
        ExportJob? Selection() => (list.SelectedItem as ListBoxItem)?.Tag as ExportJob;
        var cancel = ActionButton(Labels.Translate("ui.ExportQueueView.cancel_job", "Cancel job"), () =>
        {
            if (Selection() is { Done: false } job) CancelJob(job);
        });
        cancel.Tag = "export-queue-cancel";
        var remove = ActionButton(Labels.Translate("ui.ExportQueueView.remove_from_history", "Remove from history"), () =>
        {
            if (Selection() is { Done: true } job) RemoveJob(job);
        });
        remove.Tag = "export-queue-remove";
        var actions = Row(cancel, remove);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        var right = new DockPanel { Margin = new Thickness(20, 6, 0, 0), Children = { header, actions, scroll } };
        var empty = new TextBlock
        {
            Text = Labels.Translate("ui.ExportQueueView.no_export_jobs", "No export jobs"), Opacity = .7,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var body = new Grid { ColumnDefinitions = new("4*,5*"), Children = { list, right, empty } };
        Grid.SetColumn(right, 1);
        Grid.SetColumnSpan(empty, 2);
        DockPanel.SetDock(top, Dock.Top);
        window.Content = new DockPanel { Margin = new Thickness(20), Children = { top, body } };

        // Preserve list containers and text selection when the encoder posts progress.
        var rows = new List<(ExportJob Job, ListBoxItem Item, TextBlock Status, ProgressBar Progress, ExportState? State)>();
        ExportJob? displayed = null;
        ExportState? displayedState = null;
        void UpdateDetails()
        {
            var job = Selection();
            right.IsVisible = job != null;
            if (job == null) { displayed = null; return; }
            if (!ReferenceEquals(displayed, job) || displayedState != job.State)
            {
                if (!ReferenceEquals(displayed, job)) scroll.Offset = default;
                DescribeExport(details, job);
                displayed = job;
                displayedState = job.State;
                cancel.IsVisible = !job.Done;
                cancel.IsEnabled = job.State != ExportState.Stopping;
                remove.IsVisible = job.Done;
            }
            bar.Value = job.State == ExportState.Completed ? 1 : job.Progress;
            stateLabel.Text = $"{Labels.Translate("ui.Export.export_details", "Export details")}  ·  {QueueStateText(job.State)}  {bar.Value:P0}";
        }
        list.SelectionChanged += (_, _) => UpdateDetails();

        void Refresh(ExportJob? focus)
        {
            var previous = focus ?? Selection();
            var index = list.SelectedIndex;
            for (int i = rows.Count - 1; i >= 0; --i)
            {
                if (i < exportHistory.Count && ReferenceEquals(rows[i].Job, exportHistory[i])) continue;
                list.Items.RemoveAt(i);
                rows.RemoveAt(i);
            }
            for (int i = rows.Count; i < exportHistory.Count; i++)
            {
                var job = exportHistory[i];
                var name = new TextBlock
                {
                    Text = Path.GetFileName(job.Path), TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = FontWeight.SemiBold
                };
                var info = new TextBlock { Opacity = .8, TextTrimming = TextTrimming.CharacterEllipsis };
                var progress = new ProgressBar { Minimum = 0, Maximum = 1, Height = 3 };
                var item = new ListBoxItem
                {
                    Tag = job, Padding = new Thickness(12, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new StackPanel { Spacing = 6, Children = { name, info, progress } }
                };
                ToolTip.SetTip(item, job.Path);
                AutomationProperties.SetName(item, job.Path);
                rows.Add((job, item, info, progress, null));
                list.Items.Add(item);
            }

            int waiting = 0, running = 0;
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                var job = row.Job;
                if (job.State == ExportState.Waiting) waiting++;
                if (job.State is ExportState.Running or ExportState.Stopping) running++;
                if (row.Progress.Value == job.Progress && row.State == job.State) continue;
                row.State = job.State;
                rows[i] = row;
                row.Progress.Value = job.Progress;
                row.Progress.IsVisible = !job.Done && job.State != ExportState.Waiting;
                var state = QueueStateText(job.State);
                row.Status.Text = row.Progress.IsVisible ? $"{state}  {job.Progress:P0}   ·   {job.SequenceName}"
                    : $"{state}   ·   {job.SequenceName}";
                AutomationProperties.SetHelpText(row.Item, row.Status.Text);
            }
            summary.Text = Labels.Format("ui.ExportQueueView.0_jobs_1_running_2_queued", "{0} jobs    ·    {1} running    ·    {2} queued", rows.Count, running, waiting);
            start.IsEnabled = exportHistory.Any(job => job.State == ExportState.Waiting && !job.Gate.Task.IsCompleted);
            empty.IsVisible = rows.Count == 0;
            list.IsVisible = rows.Count != 0;
            if (rows.Count != 0)
            {
                int target = rows.FindIndex(row => ReferenceEquals(row.Job, previous));
                list.SelectedIndex = target >= 0 ? target : Math.Clamp(index, 0, rows.Count - 1);
                if (focus != null) list.ScrollIntoView(list.SelectedIndex);
            }
            UpdateDetails();
        }
        window.Closed += (_, _) =>
        {
            queueWindow = null;
            refreshQueueWindow = null;
        };
        Refresh(selected ?? exportHistory.LastOrDefault(job => !job.Done) ?? exportHistory.LastOrDefault());
        window.Show(this);
        queueWindow = window;
        refreshQueueWindow = Refresh;
    }
}
