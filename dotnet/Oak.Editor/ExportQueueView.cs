using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private Action<ExportJob?>? refreshQueueWindow;

    // The window observes jobs owned by the workspace. Closing it never cancels a render.
    /// <summary>Refresh queue rows and any open details view.</summary>
    private void UpdateExportQueue() => refreshQueueWindow?.Invoke(null);

    /// <summary>Localize a job state for display.</summary>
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

    /// <summary>Summarize output settings and job progress.</summary>
    private static void DescribeExport(PropertyDetails panel, ExportJob job)
    {
        // Format elapsed time for the details view.
        static string Seconds(Rational time) => $"{(decimal)time.Numerator / time.Denominator:0.###} s";
        // Format job timestamps for local display.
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
        var format = ExportFormat.For(job.Preset);
        if (!format.AudioOnly)
        {
            string video = $"{format.VideoName(job.Preset)} · {format.Container}";
            panel.Detail(Labels.Translate("ui.AssistantSetup.video", "Video"), video);
            panel.Detail(Labels.Translate("ui.ExportQueueView.picture", "Picture"), job.VideoInfo);
            if (ExportFormat.Quality(job.Preset))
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
        var codec = job.Settings.AudioCodec ?? format.AudioOptions[0];
        var audio = codec + (ExportFormat.Lossy(codec) ? $" · {job.Settings.AacKbps} kb/s" : "") +
            (format.AudioOnly ? $" · {format.Container}" : "");
        panel.Detail(Labels.Translate("ui.ExportDialogs.audio", "Audio"), job.Settings.IncludeAudio
            ? $"{audio} · 48 kHz · {Labels.Translate("ui.ChannelDialog.stereo", "Stereo")}" : Labels.Translate("ui.AssistantPanel.off", "Off"));
        panel.Section(Labels.Translate("ui.ExportQueueView.job_history", "Job history"));
        panel.Detail(Labels.Translate("ui.ExportQueueView.queued2", "Queued"), Date(job.Created));
        if (job.Started is { } start) panel.Detail(Labels.Translate("ui.ExportQueueView.started", "Started"), Date(start));
        if (job.Finished is { } end) panel.Detail(Labels.Translate("ui.ExportQueueView.finished", "Finished"), Date(end));
    }

    /// <summary>Show export history with actions for the selected job.</summary>
    private void ShowExportQueue(ExportJob? selected = null)
    {
        if (!Delivery.IsVisible) SelectPage("deliver");
        refreshQueueWindow?.Invoke(selected);
    }

    private void ConfigureQueue()
    {
        var window = JobQueue;
        window.DataContext = new Oak.Views.QueueModel();
        window.Background = Panels.Surface;
        var list = window.Jobs;
        var summary = window.Summary;
        var start = window.Start;
        start.Click += (_, _) => Try(StartQueue);
        var details = new PropertyDetails { Tag = "export-queue-details" };
        var scroll = window.Details;
        scroll.Content = details;
        var stateLabel = window.StateLabel;
        var bar = window.Progress;
        var right = window.DetailsPanel;
        var empty = window.EmptyMessage;
        ExportJob? Selection() => (list.SelectedItem as ListBoxItem)?.Tag as ExportJob;
        window.ClearCompleted.Content = Local("清除已完成", "Clear completed");
        ToolTip.SetTip(window.ClearCompleted, Local("仅移除成功记录，保留输出文件", "Remove successful entries only. Keep output files."));
        window.ClearCompleted.Click += (_, _) =>
        {
            exportHistory.RemoveAll(j => j.Done && j.State == ExportState.Completed);
            UpdateExportQueue();
        };
        window.ShowOutput.Content = Local("打开输出目录", "Open output folder");
        window.ShowOutput.Click += (_, _) => Try(() =>
        {
            if (Selection() is not { } job) return;
            var folder = Path.GetDirectoryName(Path.GetFullPath(job.Path))!;
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        });
        window.CopyFailure.Content = Local("复制错误", "Copy error");
        window.CopyFailure.Click += async (_, _) =>
        {
            if (Selection()?.Error is not { } message || Clipboard is not { } clipboard) return;
            try { await clipboard.SetTextAsync(message); }
            catch (Exception error) { status.Text = error.Message; }
        };
        var import = window.ImportResult;
        import.Content = Local("导回素材库", "Import to bin");
        import.Click += (_, _) => Try(() =>
        {
            if (Selection() is not { State: ExportState.Completed } job) return;
            if (!File.Exists(job.Path)) throw new FileNotFoundException(job.Path);
            var path = Path.GetFullPath(job.Path);
            if (!document.Sources.Any(f => Path.GetFullPath(f.Path) == path))
                FileAction(Operation.Import, path);
            var source = document.Sources.FirstOrDefault(f => Path.GetFullPath(f.Path) == path);
            if (source.Id == 0) return;
            mediaSearch.Text = "";
            var parent = entries.FirstOrDefault(e => e.Id == source.Id)?.Parent;
            bins.SelectedItem = bins.Items.OfType<Folder>().FirstOrDefault(f => f.Id == parent);
            DrawBrowser();
            SelectPage("media");
            ShowSource(source);
        });
        var cancel = window.CancelJob;
        cancel.Click += (_, _) => Try(() =>
        {
            if (Selection() is { Done: false } job) CancelJob(job);
        });
        var remove = window.RemoveJob;
        remove.Click += (_, _) => Try(() =>
        {
            if (Selection() is { Done: true } job) RemoveJob(job);
        });

        // Preserve list containers and text selection when the encoder posts progress.
        var rows = new List<(ExportJob Job, ListBoxItem Item, TextBlock Status, ProgressBar Progress, ExportState? State)>();
        ExportJob? displayed = null;
        ExportState? displayedState = null;
        // Update details and actions after a selection change.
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
                window.ShowOutput.IsVisible = job.State == ExportState.Completed;
                window.CopyFailure.IsVisible = !string.IsNullOrWhiteSpace(job.Error);
                import.IsVisible = job.State == ExportState.Completed;
            }
            bar.Value = job.State == ExportState.Completed ? 1 : job.Progress;
            stateLabel.Text = $"{Labels.Translate("ui.Export.export_details", "Export details")}  ·  {QueueStateText(job.State)}  {bar.Value:P0}";
        }
        list.SelectionChanged += (_, _) => UpdateDetails();

        // Rebuild the list while preserving the selected job.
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
                if (job.SourceSequence is { } source)
                {
                    void QueueCopy(string? target)
                    {
                        if (!exportHistory.Contains(job) || !document.Sequences.Any(s => s.Id == source)) return;
                        _ = StartSequenceExport(source, job.Preset, job.Captions, job.Quality, job.Settings, target, true, job.Draft);
                    }
                    var edit = Item(Local("编辑任务（使用当前序列版本）", "Edit job using current sequence"), () =>
                    {
                        if (editingJob != null || !job.Parked || job.Scheduled || selected?.Id != source) return;
                        captureDelivery?.Invoke();
                        BuildDelivery(job);
                    });
                    var retry = Item(Local("重新排队（当前序列版本）", "Retry with current sequence"), () => QueueCopy(job.Path));
                    item.ContextMenu = new ContextMenu { Items =
                    {
                        Item(Local("复制到队列（当前序列版本）", "Queue copy with current sequence"), () => QueueCopy(null)),
                        edit, retry
                    } };
                    item.ContextMenu.Opening += (_, _) => edit.IsEnabled = editingJob == null && job.Draft != null && job.Parked && !job.Scheduled && selected?.Id == source;
                    item.ContextMenu.Opening += (_, _) => retry.IsEnabled = job.State is ExportState.Failed or ExportState.Cancelled;
                }
                var earlier = Item(Local("上移", "Move up"), () => MoveQueuedJob(job, -1));
                var later = Item(Local("下移", "Move down"), () => MoveQueuedJob(job, 1));
                var actions = item.ContextMenu ??= new ContextMenu();
                actions.Items.Add(earlier);
                actions.Items.Add(later);
                actions.Opening += (_, _) =>
                {
                    bool Peer(ExportJob j) => j.Parked && j.Scheduled == job.Scheduled;
                    earlier.IsEnabled = job.Parked && exportHistory.TakeWhile(j => j != job).Any(Peer);
                    later.IsEnabled = job.Parked && exportHistory.SkipWhile(j => j != job).Skip(1).Any(Peer);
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
            start.IsEnabled = editingJob == null && exportHistory.Any(job => job.Parked && !job.Scheduled);
            ToolTip.SetTip(start, editingJob == null ? null : Local("请先更新任务或取消修改", "Update or cancel the job edit first"));
            window.ClearCompleted.IsEnabled = exportHistory.Any(j => j.Done && j.State == ExportState.Completed);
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
        Refresh(null);
        refreshQueueWindow = Refresh;
    }
}
