using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    // A linked selection often starts with the picture. Resolve audio by track
    // membership, and never choose an arbitrary clip from a multi-selection.
    /// <summary>Resolve the clip used for loudness analysis.</summary>
    private static ulong? LoudnessClip(IReadOnlyList<TimelineTrack> tracks, ulong[] selection)
    {
        var ids = selection.ToHashSet();
        ulong? result = null;
        foreach (var track in tracks)
        {
            if (track.Media != TrackMedia.Audio) continue;
            foreach (var block in track.Blocks)
            {
                if (!block.IsClip || !ids.Contains(block.Id)) continue;
                if (track.Locked || result.HasValue) return null;
                result = block.Id;
            }
        }
        return result;
    }

    /// <summary>Configure loudness measurement and normalization for the chosen scope.</summary>
    private void LoudnessDialog()
    {
        if (selected is not { } seq) return;
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        var clip = LoudnessClip(document.Tracks(seq.Id), timeline.Selection());
        long revision = document.Revision;
        var options = new LoudnessOptions(clip.HasValue);
        bool updating = false;

        // Localize loudness controls.
        static string Text(string key, string zh, string en) => Labels.Translate(key, Local(zh, en));
        // Describe a normalization target preset.
        static string PresetLabel(LoudnessPreset preset) => preset switch
        {
            LoudnessPreset.Streaming => Text("audio.normalize.preset.streaming", "流媒体 / YouTube（-14 LUFS）", "Streaming / YouTube (-14 LUFS)"),
            LoudnessPreset.Podcast => Text("audio.normalize.preset.podcast", "播客 / 网页（-16 LUFS）", "Podcast / Web (-16 LUFS)"),
            LoudnessPreset.BroadcastEbu => Text("audio.normalize.preset.ebu_r128", "广播 EBU R128（-23 LUFS）", "Broadcast EBU R128 (-23 LUFS)"),
            LoudnessPreset.BroadcastAtsc => Text("audio.normalize.preset.atsc_a85", "广播 ATSC A/85（-24 LUFS）", "Broadcast ATSC A/85 (-24 LUFS)"),
            _ => Text("audio.normalize.preset.custom", "自定义", "Custom")
        };
        string sequenceScope = Text("audio.normalize.scope.sequence", "序列（主总线）", "Sequence (Master Bus)");
        var scope = new ComboBox
        {
            Tag = "loudness-scope",
            ItemsSource = clip.HasValue
                ? new[] { sequenceScope, Text("audio.normalize.scope.clip", "所选片段", "Selected Clip") }
                : new[] { sequenceScope },
            SelectedIndex = 0,
            IsEnabled = clip.HasValue,
            MinWidth = 220
        };
        var preset = new ComboBox
        {
            Tag = "loudness-preset",
            ItemsSource = LoudnessOptions.Presets.Select(PresetLabel).ToArray(),
            SelectedIndex = (int)options.Preset,
            MinWidth = 220
        };
        var target = new NumericUpDown
        {
            Tag = "loudness-target-lufs",
            Minimum = (decimal)LoudnessOptions.MinimumTargetLufs,
            Maximum = (decimal)LoudnessOptions.MaximumTargetLufs,
            Increment = 0.5m,
            Value = (decimal)options.TargetLufs,
            FormatString = "0.0",
            Width = 140
        };
        var peakEnabled = new CheckBox
        {
            Tag = "loudness-true-peak-enable",
            Content = Text("audio.normalize.true_peak_limit", "启用真峰值保护", "True Peak Limit"),
            IsChecked = options.TruePeakEnabled
        };
        var peak = new NumericUpDown
        {
            Tag = "loudness-max-true-peak",
            Minimum = (decimal)LoudnessOptions.MinimumTruePeakDbfs,
            Maximum = (decimal)LoudnessOptions.MaximumTruePeakDbfs,
            Increment = 0.1m,
            Value = (decimal)options.MaxTruePeakDbfs,
            FormatString = "0.0",
            Width = 140
        };
        var measurement = new TextBlock { Tag = "loudness-measurement", TextWrapping = TextWrapping.Wrap };
        var error = new TextBlock { Tag = "loudness-error", Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        string title = Text("audio.normalize.title", "响度归一化", "Normalize Loudness");
        var apply = new Button { Content = Text("audio.normalize.apply", "应用归一化", "Normalize"), IsDefault = true };
        var measure = new Button { Tag = "loudness-measure", Content = Labels.Translate("ui.LoudnessDialog.measure_sequence", "Measure Sequence") };
        var scopeHint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            IsVisible = !clip.HasValue,
            Text = clip.HasValue
                ? Labels.Translate("ui.LoudnessDialog.clip_loudness_is_measured_during_normalization", "Clip loudness is measured during normalization.")
                : Labels.Translate("ui.LoudnessDialog.to_normalize_a_clip_select_one", "To normalize a clip, select one audio clip on an unlocked track.")
        };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true };
        var dialog = new Oak.Views.LoudnessView { DataContext = new Oak.Views.DialogHeading(title) };

        // Dismiss validation feedback after input changes.
        void ClearError() => error.Text = "";
        // Reveal values for custom targets.
        void ShowCustom()
        {
            updating = true;
            preset.SelectedIndex = (int)LoudnessPreset.Custom;
            updating = false;
        }
        // Keep the selected preset consistent with numeric inputs.
        void SyncPreset()
        {
            updating = true;
            target.Value = (decimal)options.TargetLufs;
            peakEnabled.IsChecked = options.TruePeakEnabled;
            peak.Value = (decimal)options.MaxTruePeakDbfs;
            peak.IsEnabled = options.TruePeakEnabled;
            updating = false;
        }
        // Reject analysis that no longer describes the edited revision.
        void CheckRevision()
        {
            if (selected?.Id != seq.Id || document.Revision != revision)
                throw new InvalidOperationException(Labels.Translate("ui.LoudnessDialog.the_project_changed_reopen_normalize_loudness", "The project changed; reopen Normalize Loudness."));
        }

        scope.SelectionChanged += (_, _) =>
        {
            options.SelectScope(scope.SelectedIndex == 1 ? LoudnessScope.SelectedClip : LoudnessScope.Sequence);
            // The measurement ABI reads the sequence master bus only.
            measure.IsEnabled = options.Scope == LoudnessScope.Sequence;
            scopeHint.IsVisible = !clip.HasValue || !measure.IsEnabled;
            measurement.Text = "";
            ClearError();
        };
        preset.SelectionChanged += (_, _) =>
        {
            if (updating || preset.SelectedIndex < 0) return;
            options.SelectPreset(LoudnessOptions.Presets[preset.SelectedIndex]);
            SyncPreset();
            ClearError();
        };
        target.ValueChanged += (_, _) =>
        {
            if (updating || target.Value is not decimal value) return;
            options.SetTargetLufs((double)value);
            ShowCustom();
            ClearError();
        };
        peakEnabled.IsCheckedChanged += (_, _) =>
        {
            if (updating) return;
            options.SetTruePeakEnabled(peakEnabled.IsChecked == true);
            peak.IsEnabled = options.TruePeakEnabled;
            ShowCustom();
            ClearError();
        };
        peak.ValueChanged += (_, _) =>
        {
            if (updating || peak.Value is not decimal value) return;
            options.SetMaxTruePeakDbfs((double)value);
            ShowCustom();
            ClearError();
        };
        measure.Click += (_, _) =>
        {
            try
            {
                CheckRevision();
                if (options.Scope != LoudnessScope.Sequence) return;
                var result = document.MeasureLoudness(seq.Id);
                measurement.Text = result is { } value && value.IsFinite
                    ? FormattableString.Invariant($"{Text("audio.normalize.current_measurement", "当前测量结果", "Measured Loudness")}: {value.IntegratedLufs:0.0} LUFS / {value.PeakDbfs:0.0} dBFS")
                    : Text("audio.normalize.measurement_silent", "音频为静音或无法测量", "Audio is silent or could not be measured");
                ClearError();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        apply.Click += (_, _) =>
        {
            try
            {
                CheckRevision();
                if (target.Value is not decimal targetValue)
                    throw new ArgumentException(Labels.Translate("ui.LoudnessDialog.enter_a_target_loudness", "Enter a target loudness."));
                double targetLufs = (double)targetValue;
                double? ceiling = null;
                if (peakEnabled.IsChecked == true)
                {
                    if (peak.Value is not decimal peakValue)
                        throw new ArgumentException(Labels.Translate("ui.LoudnessDialog.enter_a_maximum_true_peak", "Enter a maximum true peak."));
                    ceiling = (double)peakValue;
                }
                LoudnessOptions.ValidateTargets(targetLufs, ceiling);
                LoudnessNormalization result = default;
                Change(() => result = options.Scope == LoudnessScope.SelectedClip
                    ? document.NormalizeClipLoudness(seq.Id, clip ?? throw new InvalidOperationException(Labels.Select), targetLufs, ceiling)
                    : document.NormalizeSequenceLoudness(seq.Id, targetLufs, ceiling));
                if (result.Applied)
                {
                    string suffix = result.PeakClamped
                        ? $" ({Text("audio.normalize.peak_clamped", "受真峰值保护限制", "peak limited")})" : "";
                    status.Text = FormattableString.Invariant($"{title}: {result.GainDb:+0.0;-0.0;0.0} dB{suffix}");
                }
                else status.Text = $"{title}: {Text("audio.normalize.no_change", "已达到目标响度", "already at target")}";
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Fields.Children.Insert(0, Field(Text("audio.normalize.scope", "作用范围", "Scope"), scope));
        dialog.Fields.Children.Insert(1, scopeHint);
        dialog.Fields.Children.Insert(2, Field(Text("audio.normalize.preset", "标准预设", "Preset"), preset));
        dialog.Fields.Children.Insert(3, Field(Text("audio.normalize.target_lufs", "目标响度（LUFS）", "Target Loudness (LUFS)"), target));
        dialog.Fields.Children.Insert(4, peakEnabled);
        dialog.Fields.Children.Insert(5, Field(Text("audio.normalize.max_true_peak", "真峰值上限（dBFS）", "Max True Peak (dBFS)"), peak));
        dialog.Fields.Children.Insert(6, measurement);
        dialog.Fields.Children.Insert(7, error);
        dialog.Fields.Children.Insert(8, Row(apply, measure, cancel));
        _ = dialog.ShowDialog(this);
    }
}
