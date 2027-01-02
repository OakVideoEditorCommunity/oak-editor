using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Quercus;

internal sealed partial class Workspace
{
    private readonly Dictionary<Button, CancellationTokenSource> exports = [];
    private readonly StackPanel exportRows = new() { Spacing = 3 };
    private readonly ScrollViewer exportPanel = new() { MaxHeight = 150, IsVisible = false };

    /// <summary>Identify operations that require an export destination.</summary>
    private static bool IsExport(Operation op) =>
        op is Operation.Video or Operation.CleanVideo or Operation.ProRes or Operation.Wave;

    /// <summary>Map a command to its encoder preset and caption policy.</summary>
    private static (ExportPreset Preset, bool Captions, string Title) Profile(Operation op) => op switch
    {
        Operation.Video => (ExportPreset.H264, true, Labels.VideoExport),
        Operation.CleanVideo => (ExportPreset.H264, false, Labels.CleanExport),
        Operation.ProRes => (ExportPreset.ProRes, true, Labels.ProResExport),
        Operation.Wave => (ExportPreset.Wave, false, Labels.WaveExport),
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    /// <summary>Describe the selected output format and subtitle treatment.</summary>
    private static string ExportTitle(ExportPreset preset, bool captions) => preset switch
    {
        ExportPreset.H264 => captions ? Labels.VideoExport : Labels.CleanExport,
        ExportPreset.ProRes => Labels.ProResExport,
        ExportPreset.Wave => Labels.WaveExport,
        ExportPreset.Hevc => Labels.Translate("ui.Export.hevc_export", "HEVC export"),
        ExportPreset.H264Mkv => Labels.Translate("ui.Export.h_264_matroska_export", "H.264 Matroska export"),
        ExportPreset.Flac => Labels.Translate("ui.Export.flac_export", "FLAC export"),
        ExportPreset.M4a => Labels.Translate("ui.Export.m4a_export", "M4A export"),
        _ => ExportFormat.For(preset).Container + " · " + (ExportFormat.For(preset).AudioOnly ? preset.ToString() : ExportFormat.For(preset).VideoName(preset))
    };

    /// <summary>Choose a file using the command defaults.</summary>
    private Task<string?> ChooseExport(Operation operation, Window? owner = null)
    {
        var (preset, captions, _) = Profile(operation);
        return ChooseExport(preset, captions, owner);
    }

    /// <summary>Filter the save dialog by the selected preset.</summary>
    private async Task<string?> ChooseExport(ExportPreset preset, bool captions, Window? owner = null)
    {
        string title = ExportTitle(preset, captions);
        string ext = EditorSession.ExportExtension(preset)[1..];
        using var file = await (owner ?? this).StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title, DefaultExtension = ext, ShowOverwritePrompt = false,
            FileTypeChoices = [new FilePickerFileType(title) { Patterns = [$"*.{ext}"] }]
        });
        if (file == null) return null;
        return file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
    }

    /// <summary>Capture the existing target identity when the user approves replacement.</summary>
    private async Task<ExportReplacement?> ConfirmExportReplacement(string path, Window? owner = null)
    {
        string target = Path.GetFullPath(path);
        if (Directory.Exists(target)) throw new IOException(Labels.Translate("ui.Export.specify_a_file_name", "Specify a file name."));
        if (!File.Exists(target)) return null;

        // The save picker cannot cover typed paths or delayed queue entries.
        // Bind approval to the version that was present before opening the prompt.
        var candidate = new ExportReplacement(target);
        var prompt = new Oak.Views.ReplaceExportView { DataContext = new Oak.Views.DialogHeading(Labels.Translate("ui.Export.replace_existing_file", "Replace existing file?")), Tag = "export-overwrite" };
        var cancel = ActionButton(Labels.Translate("ui.CameraWizard.cancel", "Cancel"), () => prompt.Close(false));
        cancel.Tag = "export-overwrite-cancel";
        cancel.IsCancel = cancel.IsDefault = true;
        var replace = ActionButton(Labels.Translate("ui.Export.replace", "Replace"), () => prompt.Close(true));
        replace.Tag = "export-overwrite-confirm";
        prompt.Message2.Text = Labels.Translate("ui.Export.this_file_already_exists_replace_it", "This file already exists. Replace it?");
        prompt.Message3.Text = target;
        prompt.Fields.Children.Insert(2, Row(cancel, replace));
        if (!await prompt.ShowDialog<bool>(owner ?? this) || windowClosed) throw new OperationCanceledException();
        return candidate;
    }

    /// <summary>Forward command defaults to the configurable export path.</summary>
    private Task Export(ulong sequence, string path, Operation operation, ExportReplacement? replacement)
    {
        var (preset, captions, _) = Profile(operation);
        return Export(sequence, path, preset, captions, null, replacement: replacement);
    }

    private enum ExportState { Waiting, Running, Stopping, Completed, Cancelled, Failed }

    // UI state is dispatcher-owned. Only the gate, cancellation token and
    // progress callback cross into the encoder's serial snapshot queue.
    private sealed class ExportJob(string path, Sequence sequence, ExportPreset preset, bool captions,
        VideoQuality? quality, ExportSettings settings, Rational duration)
    {
        public string Path { get; } = path;
        public ulong? SourceSequence { get; init; }
        public string SequenceName { get; } = sequence.Name;
        public string VideoInfo { get; } = $"{sequence.Width} × {sequence.Height} · {(double)sequence.FrameRate.Numerator / sequence.FrameRate.Denominator:0.###} fps";
        public ExportPreset Preset { get; } = preset;
        public bool Captions { get; } = captions;
        public VideoQuality? Quality { get; } = quality;
        public ExportSettings Settings { get; } = settings;
        public Rational Duration { get; } = duration;
        public DateTime Created { get; } = DateTime.Now;
        public DateTime? Started { get; set; }
        public DateTime? Finished { get; set; }
        public double Progress { get; set; }
        public string? Error { get; set; }
        public ExportState State { get; set; }
        public bool Done => Finished.HasValue;
        public ExportStartGate Gate { get; set; } = null!;
        public DeliveryDraft? Draft { get; init; }
        public bool Scheduled { get; set; }
        public bool Parked => State == ExportState.Waiting && !Gate.Task.IsCompleted;
        public CancellationTokenSource Cancel { get; } = new();
    }

    private readonly List<ExportJob> exportHistory = [];

    /// <summary>Start waiting jobs without restarting completed entries.</summary>
    private void StartQueue()
    {
        if (editingJob != null) return;
        foreach (var job in exportHistory)
            if (job.Parked) job.Scheduled = true;
        AdvanceQueue();
        UpdateExportQueue();
    }

    private void AdvanceQueue()
    {
        if (exportHistory.Any(j => !j.Done && j.Gate.Task.IsCompleted)) return;
        exportHistory.FirstOrDefault(j => j.Scheduled && j.Parked)?.Gate.TrySetResult();
    }

    private void MoveQueuedJob(ExportJob job, int direction)
    {
        int i = exportHistory.IndexOf(job);
        if (i < 0 || !job.Parked) return;
        for (int j = i + direction; j >= 0 && j < exportHistory.Count; j += direction)
        {
            var other = exportHistory[j];
            if (!other.Parked || other.Scheduled != job.Scheduled) continue;
            (exportHistory[i], exportHistory[j]) = (other, job);
            refreshQueueWindow?.Invoke(job);
            return;
        }
    }

    /// <summary>Request cancellation once and keep the job visible until it stops.</summary>
    private void CancelJob(ExportJob job)
    {
        if (job.Done || job.State == ExportState.Stopping) return;
        job.State = ExportState.Stopping;
        if (editingJob == job) BuildDelivery();
        job.Cancel.Cancel();
        UpdateExportQueue();
    }

    /// <summary>Only discard history rows whose work has ended.</summary>
    private void RemoveJob(ExportJob job)
    {
        if (job.Done) exportHistory.Remove(job);
        UpdateExportQueue();
    }

    /// <summary>Run the sequence export while tracking progress, cancellation and output
    /// replacement.</summary>
    private async Task Export(ulong sequence, string path, ExportPreset preset, bool burnCaptions,
        VideoQuality? quality, ExportSettings? settings = null, bool queueOnly = false, ExportReplacement? replacement = null, OakEffects.CompositionExport? composition = null, DeliveryDraft? draft = null, ExportJob? editing = null)
    {
        string name = Path.GetFileName(path);
        settings ??= new();
        ExportJob job;
        try
        {
            job = new(path, composition?.Format ?? document.Sequences.Single(s => s.Id == sequence), preset, burnCaptions,
                quality, settings, composition?.Duration ?? settings.Duration(document.Length(sequence)))
                { SourceSequence = composition == null ? sequence : null, Draft = draft };
            if (editing != null && (!editing.Parked || editing.Scheduled || !exportHistory.Contains(editing)))
                throw new InvalidOperationException(Local("任务已开始或已取消", "Job started or cancelled"));
            job.Gate = new ExportStartGate(job.Cancel, editing?.Gate);
        }
        catch (Exception error) { ReportActivity($"{name} · {OperationError(error)}", Notice.Error); return; }

        using var cancel = job.Cancel;
        var row = ActionButton($"{Labels.ExportWaiting} · {name} · {Labels.CancelExport}", () => CancelJob(job));
        ToolTip.SetTip(row, path);
        var detail = ActionButton(Labels.Translate("ui.Export.export_details", "Export details"), () => ShowExportQueue(job));
        var strip = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6,
            Children = { detail, row } };
        using var registration = cancel.Token.Register(() =>
        {
            row.IsEnabled = false;
            row.Content = $"{Labels.ExportStopping} · {name}";
        });
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (windowClosed || job.Done || cancel.IsCancellationRequested) return;
                job.Started ??= DateTime.Now;
                job.State = ExportState.Running;
                job.Progress = value;
                row.Content = $"{Labels.CancelExport} · {name} · {value:P0}";
                UpdateExportQueue();
            });
            if (!queueOnly) job.Gate.TrySetResult();
            var work = composition != null
                ? document.ExportEffects(path, () => () => composition.Encode(path,progress,cancel.Token), job.Gate.Task,cancel.Token)
                : document.ExportAsync(sequence, path, preset, progress, cancel.Token,
                burnCaptions, quality, settings, job.Gate.Task, replacement);
            exports.Add(row, cancel);
            if (editing == null) exportHistory.Add(job);
            else
            {
                exportHistory[exportHistory.IndexOf(editing)] = job;
                BuildDelivery();
            }
            exportRows.Children.Add(strip);
            exportPanel.IsVisible = true;
            // Once enqueued, always await the worker, even if the desktop
            // refuses to open a new window. Never orphan a held snapshot.
            if (queueOnly)
            {
                try { ShowExportQueue(job); }
                catch (Exception error)
                {
                    cancel.Cancel();
                    try { await work; } catch (OperationCanceledException) { }
                    throw new InvalidOperationException(error.Message, error);
                }
            }
            else UpdateExportQueue();
            await work;
            job.State = ExportState.Completed;
            job.Progress = 1;
            if (!windowClosed) ReportActivity($"{Labels.Exported}   {path}", Notice.Task);
        }
        catch (OperationCanceledException)
        {
            job.State = ExportState.Cancelled;
            if (!windowClosed && exportHistory.Contains(job)) status.Text = $"{Labels.Cancelled}   {path}";
        }
        catch (Exception error)
        {
            job.State = ExportState.Failed;
            job.Error = error.Message;
            if (!windowClosed) ReportActivity($"{name} · {OperationError(error)}", Notice.Error);
        }
        finally
        {
            job.Finished = DateTime.Now;
            AdvanceQueue();
            exports.Remove(row);
            if (!windowClosed)
            {
                exportRows.Children.Remove(strip);
                exportPanel.IsVisible = exportRows.Children.Count > 0;
                UpdateExportQueue();
            }
        }
    }
}
