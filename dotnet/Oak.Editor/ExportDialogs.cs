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
    private static readonly VideoQualityMode[] QualityModes =
    [
        VideoQualityMode.Crf,
        VideoQualityMode.Cqp,
        VideoQualityMode.Megabits,
        VideoQualityMode.Mebibytes,
    ];

    private void SequenceExportDialog()
    {
        if (selected is not { } seq)
        {
            status.Text = Labels.Select;
            return;
        }
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        ulong sequence = seq.Id;

        var length = document.Length(sequence);
        var area = document.WorkArea(sequence);
        var dialog = new Window
        {
            Title = Labels.Translate("ui.ExportDialogs.export_sequence", "Export sequence"),
            Width = 1080, Height = 720, MinWidth = 740, MinHeight = 440,
            Background = Panels.Surface, CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        static ComboBox Options(string tag, int index, params string[] items) => new()
        {
            Tag = tag, Name = tag, ItemsSource = items, SelectedIndex = index,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var destination = new TextBox { Tag = "export-path" };
        AutomationProperties.SetName(destination, Labels.Translate("ui.ExportDialogs.output_file", "Output file"));
        var browse = new Button { Tag = "export-browse", Content = Labels.Translate("ui.ExportDialogs.browse", "Browse…") };
        var fileRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(browse, 1);
        fileRow.Children.Add(destination);
        fileRow.Children.Add(browse);

        var presets = Options("export-preset", 1, Labels.Translate("ui.ChannelDialog.custom", "Custom"),
            Labels.Translate("ui.ExportDialogs.high_quality_h_264", "High quality · H.264"),
            Labels.Translate("ui.ExportDialogs.compact_h_264", "Compact · H.264"),
            Labels.Translate("ui.ExportDialogs.master_prores_422", "Master · ProRes 422"),
            Labels.Translate("ui.ExportDialogs.audio_only_wav", "Audio only · WAV"));
        var format = Options("export-format", 0, "H.264 (MP4)", "ProRes 422 (MOV)", "WAV",
            "HEVC (MP4)", "H.264 (Matroska)", "FLAC", "M4A (AAC)");
        var range = Options("export-range", 0, Labels.Translate("ui.ExportDialogs.entire_sequence", "Entire sequence"), Labels.Translate("ui.ExportDialogs.in_to_out", "In to Out"));
        if (area.HasValue)
        {
            // Marks can outlive the last clip after a trim.
            try { _ = new ExportSettings(Range: area).Duration(length); }
            catch (ArgumentOutOfRangeException) { area = null; }
        }
        range.IsEnabled = area.HasValue;
        var mode = Options("export-quality-mode", 0, Labels.Translate("ui.ExportDialogs.constant_quality_crf", "Constant quality (CRF)"),
            "CQP", Labels.Translate("ui.ExportDialogs.target_bit_rate", "Target bit rate"), Labels.Translate("ui.ExportDialogs.target_file_size", "Target file size"));
        var value = new TextBox { Text = "18", Tag = "export-quality-value", Name = "export-quality-value",
            Width = 110, HorizontalAlignment = HorizontalAlignment.Left };
        var captions = new CheckBox { Content = Labels.Translate("ui.ExportDialogs.burn_visible_captions", "Burn visible captions"),
            IsChecked = true, Tag = "export-captions", Name = "export-captions" };
        var audio = new CheckBox { Content = Labels.Translate("ui.ExportDialogs.export_audio", "Export audio"), IsChecked = true, Tag = "export-audio" };
        int[] rates = [128, 192, 256, 320];
        var aac = Options("export-aac", 1, rates.Select(rate => $"{rate} kbps").ToArray());
        var summary = new TextBlock { Tag = "export-summary", TextWrapping = TextWrapping.Wrap };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center };

        var qualityLabel = ExportLabel("");
        var qualityPanel = new StackPanel
        {
            Spacing = 6, Children =
            {
                ExportField(ExportLabel(Labels.Translate("ui.ExportDialogs.quality_mode", "Quality mode")), mode),
                ExportField(qualityLabel, value),
            }
        };
        string videoSpecs = $"{seq.Width} × {seq.Height}  ·  {(double)seq.FrameRate.Numerator / seq.FrameRate.Denominator:0.###} fps";
        var videoSection = ExportSection(Labels.Translate("ui.AssistantSetup.video", "Video"),
            ExportField(ExportLabel(Labels.Translate("ui.ExportDialogs.match_source", "Match source")), new TextBlock { Text = videoSpecs, TextWrapping = TextWrapping.Wrap }),
            qualityPanel);
        var audioSpecs = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var rateRow = ExportField(ExportLabel(Labels.Translate("ui.ExportDialogs.aac_bit_rate", "AAC bit rate")), aac);
        var audioSection = ExportSection(Labels.Translate("ui.ExportDialogs.audio", "Audio"), audio,
            ExportField(ExportLabel(Labels.Translate("ui.ExportDialogs.codec", "Codec")), audioSpecs), rateRow);
        var captionSection = ExportSection(Labels.Translate("ui.ExportDialogs.captions", "Captions"), captions);
        var output = ExportSection(Labels.Translate("ui.ChannelDialog.output", "Output"),
            ExportField(ExportLabel(Labels.Translate("ui.ExportDialogs.file", "File")), fileRow),
            ExportField(ExportLabel(Labels.Translate("ui.ChannelDialog.preset", "Preset")), presets),
            ExportField(ExportLabel(Labels.Translate("ui.ExportDialogs.format", "Format")), format),
            ExportField(ExportLabel(Labels.Translate("ui.ExportDialogs.range", "Range")), range));
        var settingsScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Margin = new Thickness(14), Spacing = 12,
                Children = { output, videoSection, audioSection, captionSection } }
        };
        var previewFormat = new ComboBox
        {
            ItemsSource = new[] { ExportPreset.H264, ExportPreset.ProRes, ExportPreset.Wave },
            SelectedIndex = 0
        };
        var preview = ExportPreview(dialog, seq, previewFormat, captions);
        var monitor = new Grid { RowDefinitions = new("*,Auto") };
        var details = ExportSection(Labels.Translate("ui.ExportDialogs.output_summary", "Output summary"), summary);
        details.Margin = new Thickness(16, 0, 16, 14);
        Grid.SetRow(details, 1);
        monitor.Children.Add(preview);
        monitor.Children.Add(details);
        var split = new Grid { ColumnDefinitions = new("4*,Auto,6*") };
        split.ColumnDefinitions[0].MinWidth = 360;
        split.ColumnDefinitions[2].MinWidth = 300;
        var divider = NewSplitter(GridResizeDirection.Columns);
        Grid.SetColumn(divider, 1);
        monitor.MinHeight = 480;
        var previewScroll = new ScrollViewer { Content = monitor, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        previewScroll.SizeChanged += (_, e) => monitor.Height = Math.Max(monitor.MinHeight, e.NewSize.Height);
        Grid.SetColumn(previewScroll, 2);
        split.Children.Add(settingsScroll);
        split.Children.Add(divider);
        split.Children.Add(previewScroll);

        var apply = new Button { Content = Labels.Translate("ui.ExportDialogs.export", "Export"), IsDefault = true, Tag = "export-confirm",
            Background = Panels.Primary, Foreground = Panels.PrimaryText };
        var enqueue = new Button { Content = Labels.Translate("ui.ExportDialogs.add_to_queue", "Add to queue"), Tag = "export-queue" };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true, Tag = "export-cancel" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { enqueue, cancel, apply } };
        foreach (var button in buttons.Children.OfType<Button>())
        {
            button.MinWidth = 90;
            button.Padding = new Thickness(14, 7);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
        }
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16, Margin = new Thickness(16, 12) };
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(error);
        footer.Children.Add(buttons);
        var root = new Grid { RowDefinitions = new("*,Auto") };
        Grid.SetRow(footer, 1);
        root.Children.Add(split);
        root.Children.Add(footer);
        dialog.Content = root;

        ExportPreset ProfileForFormat() => format.SelectedIndex switch
        {
            0 => ExportPreset.H264, 1 => ExportPreset.ProRes, 2 => ExportPreset.Wave,
            3 => ExportPreset.Hevc, 4 => ExportPreset.H264Mkv, 5 => ExportPreset.Flac, 6 => ExportPreset.M4a,
            _ => throw new InvalidOperationException(Labels.Translate("ui.ExportDialogs.select_an_export_format", "Select an export format."))
        };
        ExportSettings Settings() => new(ProfileForFormat() is ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a || audio.IsChecked == true,
            rates[aac.SelectedIndex], range.SelectedIndex == 1 ? area : null);
        string Time(Rational time) => Timecode.Format(FrameTime.Count(time, seq.FrameRate), seq.FrameRate);
        int qualityMode = 0;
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
            if (updating || next < 0 || next >= QualityModes.Length) return;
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
                    ? await ChooseExport(preset, captions.IsChecked == true, dialog)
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
        void Submit(bool queueOnly)
        {
            try
            {
                var preset = ProfileForFormat();
                var settings = Settings();
                bool burn = preset is not (ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a) && captions.IsChecked == true;
                VideoQuality? quality = null;
                if (preset is ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc)
                {
                    int index = mode.SelectedIndex;
                    if (index < 0 || index >= QualityModes.Length)
                        throw new InvalidOperationException(Labels.Translate("ui.ExportDialogs.select_a_quality_mode", "Select a quality mode."));
                    string text = value.Text?.Trim() ?? "";
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) &&
                        !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out amount))
                        throw new ArgumentException(Labels.Translate("ui.ExportDialogs.enter_a_valid_quality_value", "Enter a valid quality value."));
                    quality = new VideoQuality(QualityModes[index], amount);
                    VideoQuality.Resolve(preset, quality, settings.Duration(length), settings.IncludeAudio ? settings.AacKbps * 1000 : 0);
                }
                string? target = null;
                if (!string.IsNullOrWhiteSpace(destination.Text))
                {
                    string file = destination.Text;
                    if (!Path.IsPathFullyQualified(file))
                        throw new IOException(Labels.Translate("ui.ExportDialogs.enter_an_absolute_path_or_browse", "Enter an absolute path or browse for a file."));
                    string ext = EditorSession.ExportExtension(preset);
                    if (Path.EndsInDirectorySeparator(file) || Directory.Exists(file))
                        throw new IOException(Labels.Translate("ui.Export.specify_a_file_name", "Specify a file name."));
                    if (!Path.HasExtension(file)) file += ext;
                    target = Path.GetFullPath(file);
                    if (!string.Equals(Path.GetExtension(target), ext, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(Labels.Format("ui.ExportDialogs.expected_file_extension_0", "Expected file extension {0}", ext));
                    if (!Directory.Exists(Path.GetDirectoryName(target)))
                        throw new IOException(Labels.Translate("ui.ExportDialogs.output_folder_does_not_exist", "Output folder does not exist."));
                }
                dialog.Close();
                _ = StartSequenceExport(sequence, preset, burn, quality, settings, target, queueOnly);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) => Submit(false);
        enqueue.Click += (_, _) => Submit(true);
        _ = dialog.ShowDialog(this);
    }

    private static TextBlock ExportLabel(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        Foreground = Panels.Muted
    };

    private static Grid ExportField(TextBlock label, Control field)
    {
        var row = new Grid { ColumnDefinitions = new("106,*"), ColumnSpacing = 8 };
        AutomationProperties.SetName(field, label.Text ?? "");
        Grid.SetColumn(field, 1);
        row.Children.Add(label);
        row.Children.Add(field);
        return row;
    }

    private static Border ExportSection(string title, params Control[] fields)
    {
        var stack = new StackPanel { Spacing = 7 };
        stack.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 3) });
        foreach (var field in fields) stack.Children.Add(field);
        return new Border
        {
            Background = App.Defaults.Light ? Brushes.White : Panels.Header,
            Padding = new Thickness(14, 12), CornerRadius = new CornerRadius(6), Child = stack
        };
    }

    private static Operation ExportOperation(ExportPreset preset, bool burnCaptions) => preset switch
    {
        ExportPreset.H264 or ExportPreset.Hevc or ExportPreset.H264Mkv => burnCaptions ? Operation.Video : Operation.CleanVideo,
        ExportPreset.ProRes => Operation.ProRes,
        ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a => Operation.Wave,
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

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

    private void TimelineExportDialog()
    {
        if (document == null) return;
        EnsureApplied();
        sequenceViewer.EndOverlay();
        transport.Stop();
        var format = new ComboBox
        {
            ItemsSource = new[] { "OTIO", "FCPXML" },
            SelectedIndex = 0,
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
            Tag = "timeline-format",
            Name = "timeline-format",
        };
        AutomationProperties.SetName(format, Labels.Translate("ui.ExportDialogs.timeline_format", "Timeline format"));
        var apply = new Button { Content = Labels.Apply, IsDefault = true, Tag = "timeline-confirm" };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true, Tag = "timeline-cancel" };
        var dialog = new Window
        {
            Title = Labels.Translate("ui.ExportDialogs.export_timeline", "Export timeline"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 10,
                Children =
                {
                    Field(Labels.Translate("ui.ExportDialogs.timeline_format", "Timeline format"), format),
                    new TextBlock { Text = Labels.ExchangeNotice, TextWrapping = TextWrapping.Wrap },
                    Row(apply, cancel),
                },
            },
        };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            if (format.SelectedIndex < 0)
            {
                format.SelectedIndex = 0;
                return;
            }
            Operation operation = format.SelectedIndex == 1 ? Operation.Fcpxml : Operation.Otio;
            dialog.Close();
            Pick(operation);
        };
        dialog.Opened += (_, _) => format.Focus();
        _ = dialog.ShowDialog(this);
    }
}
