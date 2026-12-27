using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Configure a sequence export against the current edit state.</summary>
    private void SequenceExportDialog()
    {
        if (selected == null) { status.Text = Labels.Select; return; }
        SelectPage("deliver");
    }

    private void BuildDelivery()
    {
        if (selected is not { } seq)
        {
            ExportSlot.Content = new TextBlock { Text = Labels.Select,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            return;
        }
        ulong sequence = seq.Id;

        var length = document.Length(sequence);
        var area = document.WorkArea(sequence);
        var model = new Oak.Views.ExportModel(Labels.Translate("ui.ExportDialogs.export_sequence", "Export sequence"),
            Labels.Translate("ui.ExportDialogs.export", "Export"), Labels.Discard,
            Labels.Translate("ui.ExportDialogs.add_to_queue", "Add to queue"));
        var dialog = new Oak.Views.SequenceExportView { Background = Panels.Surface, DataContext = model };

        static ComboBox Options(ComboBox box, int index, params string[] items)
        {
            box.ItemsSource = items;
            box.SelectedIndex = index;
            return box;
        }
        var destination = dialog.Destination;
        var browse = dialog.Browse;
        var presets = Options(dialog.Preset, 1, Labels.Translate("ui.ChannelDialog.custom", "Custom"),
            Labels.Translate("ui.ExportDialogs.high_quality_h_264", "High quality · H.264"),
            Labels.Translate("ui.ExportDialogs.compact_h_264", "Compact · H.264"),
            Labels.Translate("ui.ExportDialogs.master_prores_422", "Master · ProRes 422"),
            Labels.Translate("ui.ExportDialogs.audio_only_wav", "Audio only · WAV"));
        var format = Options(dialog.Format, 0, "H.264 (MP4)", "ProRes 422 (MOV)", "WAV",
            "HEVC (MP4)", "H.264 (Matroska)", "FLAC", "M4A (AAC)");
        var range = Options(dialog.Range, 0, Labels.Translate("ui.ExportDialogs.entire_sequence", "Entire sequence"), Labels.Translate("ui.ExportDialogs.in_to_out", "In to Out"));
        if (area.HasValue)
        {
            // Marks can outlive the last clip after a trim.
            try { _ = new ExportSettings(Range: area).Duration(length); }
            catch (ArgumentOutOfRangeException) { area = null; }
        }
        range.IsEnabled = area.HasValue;
        var mode = Options(dialog.Mode, 0, Labels.Translate("ui.ExportDialogs.constant_quality_crf", "Constant quality (CRF)"),
            "CQP", Labels.Translate("ui.ExportDialogs.target_bit_rate", "Target bit rate"), Labels.Translate("ui.ExportDialogs.target_file_size", "Target file size"));
        var value = dialog.Quality;
        var captions = dialog.Captions;
        var audio = dialog.Audio;
        var rates = Oak.Views.ExportModel.Rates;
        var aac = Options(dialog.Aac, 1, rates.Select(rate => $"{rate} kbps").ToArray());
        var summary = dialog.Summary;
        var error = dialog.ErrorMessage;
        var qualityLabel = dialog.QualityLabel;
        var qualityPanel = dialog.QualityPanel;
        var videoSpecs = dialog.VideoSpecs.Text = $"{seq.Width} × {seq.Height}  ·  {(double)seq.FrameRate.Numerator / seq.FrameRate.Denominator:0.###} fps";
        var videoSection = dialog.VideoSection;
        var audioSpecs = dialog.AudioSpecs;
        var rateRow = dialog.RateRow;
        var captionSection = dialog.CaptionSection;
        var previewFormat = new ComboBox
        {
            ItemsSource = new[] { ExportPreset.H264, ExportPreset.ProRes, ExportPreset.Wave },
            SelectedIndex = 0
        };
        BindExportPreview(dialog, seq, previewFormat, captions);
        var monitor = dialog.Monitor;
        BindSplitter(dialog.Divider);
        dialog.PreviewScroll.SizeChanged += (_,e) => monitor.Height = Math.Max(monitor.MinHeight,e.NewSize.Height);
        var apply = dialog.Confirm;
        apply.Background=Panels.Primary;
        apply.Foreground=Panels.PrimaryText;
        var enqueue = dialog.Enqueue;
        var cancel = dialog.Dismiss;
        cancel.Content = Local("返回剪辑", "Back to Edit");

        // Resolve the encoder preset associated with the format control.
        ExportPreset ProfileForFormat() => Oak.Views.ExportModel.Profile(format.SelectedIndex);
        // Read the current encoding parameters.
        ExportSettings Settings() => new(ProfileForFormat() is ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a || audio.IsChecked == true,
            rates[aac.SelectedIndex], range.SelectedIndex == 1 ? area : null);
        // Format a preview position in sequence time.
        string Time(Rational time) => Timecode.Format(FrameTime.Count(time, seq.FrameRate), seq.FrameRate);
        int qualityMode = 0;
        // Reflect the effective export settings in the summary.
        void UpdateSummary()
        {
            var settings = Settings();
            var profile = ProfileForFormat();
            bool audioOnly = profile is ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a;
            bool qualityVideo = profile is ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc;
            bool aacAudio = profile is ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc or ExportPreset.M4a;
            if (length.Numerator <= 0 || length.Denominator <= 0)
            {
                summary.Text = Labels.Translate("ui.ExportDialogs.empty_sequence", "Empty sequence.");
                apply.IsEnabled = enqueue.IsEnabled = browse.IsEnabled = false;
                return;
            }
            var lines = new List<string>();
            if (settings.Range is { } span) lines.Add($"{Time(span.Start)} – {Time(span.End)}");
            lines.Add($"{Labels.Duration}  {Time(settings.Duration(length))}");
            if (!audioOnly)
            {
                string codec = profile switch
                {
                    ExportPreset.H264 or ExportPreset.H264Mkv => "H.264",
                    ExportPreset.Hevc => "HEVC",
                    _ => "ProRes 422"
                };
                string quality = qualityVideo ? qualityMode switch
                {
                    0 => $"  ·  CRF {value.Text}",
                    1 => $"  ·  CQP {value.Text}",
                    2 => $"  ·  {value.Text} Mbps",
                    _ => $"  ·  {value.Text} MiB",
                } : "";
                lines.Add($"{codec}  ·  {videoSpecs}{quality}");
                lines.Add(captions.IsChecked == true ? Labels.Translate("ui.ExportDialogs.burn_visible_captions", "Burn visible captions") : Labels.Translate("ui.ExportDialogs.no_captions", "No captions"));
            }
            lines.Add(settings.IncludeAudio ? audioSpecs.Text + (aacAudio ? $"  ·  {settings.AacKbps} kbps" : "")
                : Labels.Translate("ui.ExportDialogs.no_audio", "No audio"));
            summary.Text = string.Join(Environment.NewLine, lines);
        }

        // Retain independent quality values and audio/caption choices while toggling formats.
        string[] qualityValues = ["18", "18", "16", "700"];
        bool updating = false, captionsWanted = true, audioWanted = true;
        string? previousExtension = null;
        destination.TextChanging += (_, _) => ToolTip.SetTip(destination, destination.Text);
        // Synchronize format-dependent controls and preview.
        void Refresh()
        {
            updating = true;
            var profile = ProfileForFormat();
            bool audioOnly = profile is ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a;
            bool qualityVideo = profile is ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc;
            bool aacAudio = profile is ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc or ExportPreset.M4a;
            string ext = EditorSession.ExportExtension(profile);
            destination.PlaceholderText = seq.Name + ext;
            if (previousExtension != null && previousExtension != ext && destination.Text is { Length: > 0 } path &&
                string.Equals(Path.GetExtension(path), previousExtension, StringComparison.OrdinalIgnoreCase))
                destination.Text = Path.ChangeExtension(path, ext);
            previousExtension = ext;
            previewFormat.SelectedIndex = audioOnly ? 2 : profile == ExportPreset.ProRes ? 1 : 0;
            videoSection.IsVisible = captionSection.IsVisible = !audioOnly;
            qualityPanel.IsVisible = qualityVideo;
            captions.IsEnabled = audio.IsEnabled = !audioOnly;
            captions.IsChecked = !audioOnly && captionsWanted;
            audio.IsChecked = audioOnly || audioWanted;
            string codec = aacAudio ? "AAC" : profile == ExportPreset.Flac ? "FLAC" : "PCM";
            audioSpecs.Text = codec + Labels.Translate("ui.ExportDialogs.48_khz_stereo", "  ·  48 kHz  ·  Stereo");
            audioSpecs.IsEnabled = audio.IsChecked == true;
            aac.IsEnabled = rateRow.IsVisible = aacAudio && audio.IsChecked == true;
            qualityLabel.Text = qualityMode switch
            {
                0 => Labels.Translate("ui.ExportDialogs.crf_0_51", "CRF (0–51)"),
                1 => Labels.Translate("ui.ExportDialogs.cqp_0_51", "CQP (0–51)"),
                2 => Labels.Translate("ui.ExportDialogs.rate_mbps", "Rate (Mbps)"),
                _ => Labels.Translate("ui.ExportDialogs.size_mib", "Size (MiB)"),
            };
            AutomationProperties.SetName(value, qualityLabel.Text);
            error.Text = null;
            UpdateSummary();
            updating = false;
        }
        // Switch from a preset to custom values.
        void Customize()
        {
            if (updating) return;
            presets.SelectedIndex = 0;
            Refresh();
        }
        presets.SelectionChanged += (_, _) =>
        {
            if (updating || presets.SelectedIndex <= 0) return;
            updating = true;
            int index = presets.SelectedIndex;
            format.SelectedIndex = index <= 2 ? 0 : index - 2;
            audioWanted = true;
            if (index <= 2)
            {
                aac.SelectedIndex = 1;
                mode.SelectedIndex = qualityMode = 0;
                value.Text = qualityValues[0] = index == 1 ? "18" : "23";
            }
            Refresh();
        };
        format.SelectionChanged += (_, _) => Customize();
        range.SelectionChanged += (_, _) => UpdateSummary();
        audio.IsCheckedChanged += (_, _) =>
        {
            if (updating) return;
            audioWanted = audio.IsChecked == true;
            Customize();
        };
        aac.SelectionChanged += (_, _) => Customize();
        captions.IsCheckedChanged += (_, _) =>
        {
            if (updating) return;
            captionsWanted = captions.IsChecked == true;
            UpdateSummary();
        };
        mode.SelectionChanged += (_, _) =>
        {
            int next = mode.SelectedIndex;
            if (updating || next < 0 || next >= Oak.Views.ExportModel.QualityModes.Length) return;
            updating = true;
            qualityMode = next;
            value.Text = qualityValues[next];
            updating = false;
            Customize();
        };
        value.TextChanging += (_, _) =>
        {
            if (updating) return;
            qualityValues[qualityMode] = value.Text ?? "";
            Customize();
        };
        Refresh();

        browse.Click += async (_, _) =>
        {
            browse.IsEnabled = apply.IsEnabled = enqueue.IsEnabled = false;
            try
            {
                var preset = ProfileForFormat();
                var operation = ExportOperation(preset, captions.IsChecked == true);
                var path = chooseFile == ChooseFile
                    ? await ChooseExport(preset, captions.IsChecked == true, this)
                    : await chooseFile(operation);
                if (path != null)
                {
                    destination.Text = path;
                    error.Text = null;
                }
            }
            catch (Exception ex) { error.Text = ex.Message; }
            finally { browse.IsEnabled = apply.IsEnabled = enqueue.IsEnabled = true; }
        };
        // Validate the destination and options before scheduling work.
        void Submit(bool queueOnly)
        {
            try
            {
                var (preset, burn, quality, settings, target) = model.Validate(length, area);
                error.Text = null;
                _ = StartSequenceExport(sequence, preset, burn, quality, settings, target, queueOnly);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }
        cancel.Click += (_, _) => SelectPage("edit");
        apply.Click += (_, _) => Submit(false);
        enqueue.Click += (_, _) => Submit(true);
        ExportSlot.Content = dialog;
    }

    /// <summary>Map encoder and caption choices back to a workspace operation.</summary>
    private static Operation ExportOperation(ExportPreset preset, bool burnCaptions) => preset switch
    {
        ExportPreset.H264 or ExportPreset.Hevc or ExportPreset.H264Mkv => burnCaptions ? Operation.Video : Operation.CleanVideo,
        ExportPreset.ProRes => Operation.ProRes,
        ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a => Operation.Wave,
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    /// <summary>Wait for preview work to settle before handing off the sequence.</summary>
    private async Task<bool> WaitForExportPreview()
    {
        if (!document.PreviewPending) return true;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        copying = cancel;
        status.Text = Labels.Translate("ui.ExportDialogs.waiting_for_preview_esc_to_cancel", "Waiting for preview · Esc to cancel");
        try
        {
            while (document.PreviewPending) await Task.Delay(40, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            status.Text = "";
            return true;
        }
        catch (OperationCanceledException)
        {
            status.Text = Labels.Cancelled;
            return false;
        }
        finally { copying = null; }
    }

    /// <summary>Start a configured export for the selected sequence.</summary>
    private async Task StartSequenceExport(ulong sequence, ExportPreset preset, bool burnCaptions,
        VideoQuality? quality, ExportSettings settings, string? target, bool queueOnly)
    {
        if (picking) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            string? path = target ?? (chooseFile == ChooseFile
                ? await ChooseExport(preset, burnCaptions)
                : await chooseFile(ExportOperation(preset, burnCaptions)));
            if (path == null) return;
            var replacement = await ConfirmExportReplacement(path);
            if (!await WaitForExportPreview()) return;
            _ = Export(sequence, path, preset, burnCaptions, quality, settings, queueOnly, replacement);
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception error)
        {
            status.Text = error.Message;
        }
        finally
        {
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

    /// <summary>Choose the interchange format and destination for timeline data.</summary>
    private void TimelineExportDialog()
    {
        if (document == null) return;
        EnsureApplied();
        sequenceViewer.EndOverlay();
        transport.Stop();
        var model = new Oak.Views.TimelineExportModel();
        var dialog = new Oak.Views.ExportOptionsView { DataContext = model };
        var format = dialog.FindControl<ComboBox>(Oak.Views.TimelineExportModel.FormatName)!;
        var apply = dialog.Confirm;
        var cancel = dialog.Dismiss;
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            if (model.Index < 0)
            {
                format.SelectedIndex = 0;
                return;
            }
            Operation operation = model.Index == 1 ? Operation.Fcpxml : Operation.Otio;
            dialog.Close();
            Pick(operation);
        };
        dialog.Opened += (_, _) => format.Focus();
        _ = dialog.ShowDialog(this);
    }
}
