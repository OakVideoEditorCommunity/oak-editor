using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Configure camera sources and synchronization before creating a multicam sequence.</summary>
    private async Task<(string Name, double[] Offsets)?> CameraWizard(Footage[] items, string suggested)
    {
        var name = new TextBox { Text = suggested };
        var sync = new ComboBox
        {
            ItemsSource = new[]
            {
                Labels.Translate("ui.CameraWizard.start", "Start"),
                Labels.Translate("ui.CameraWizard.audio_waveform", "Audio waveform"),
                Labels.Translate("ui.CameraWizard.timecode", "Timecode")
            },
            SelectedIndex = 0
        };

        var offsetViews = new TextBlock[items.Length];
        var statusViews = new TextBlock[items.Length];
        var files = new StackPanel { Spacing = 4 };
        for (int i = 0; i < items.Length; i++)
        {
            var offset = new TextBlock
            {
                Text = "—",
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            offsetViews[i] = offset;
            var status = new TextBlock
            {
                Text = Labels.Translate("ui.CameraWizard.waiting", "Waiting"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.75
            };
            statusViews[i] = status;
            var file = new TextBlock
            {
                Text = $"{i + 1}. {Path.GetFileName(items[i].Path)}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(file, items[i].Path);
            var row = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 12 };
            Grid.SetColumn(status, 1);
            Grid.SetColumn(offset, 2);
            row.Children.Add(file);
            row.Children.Add(status);
            row.Children.Add(offset);
            files.Children.Add(row);
        }

        var progressText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = Math.Max(1, items.Length),
            Value = 0,
            Height = 5
        };
        var cancelHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
        var progressPanel = new StackPanel
        {
            Spacing = 4,
            IsVisible = false,
            Children = { progressText, progressBar, cancelHint }
        };

        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var create = new Button { Content = Labels.Translate("ui.CameraWizard.create", "Create"), IsDefault = true, IsEnabled = false };
        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true };
        var dialog = new Oak.Views.CameraWizardView { DataContext = new Oak.Views.DialogHeading(Labels.CreateCameras) };
        dialog.Fields.Children.Insert(0, Field(Labels.Translate("ui.CameraWizard.name", "Name"), name));
        dialog.Fields.Children.Insert(1, Field(Labels.Translate("ui.CameraWizard.sync_method", "Sync method"), sync));
        dialog.Message2.Text = Labels.Translate("ui.CameraWizard.files_and_offsets_seconds", "Files and offsets (seconds)");
        dialog.Fields.Children.Insert(3, new ScrollViewer { MaxHeight = 205, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = files });
        dialog.Fields.Children.Insert(4, progressPanel);
        dialog.Fields.Children.Insert(5, error);
        dialog.Fields.Children.Insert(6, Row(create, cancel));

        var lifetime = new CancellationTokenSource();
        CancellationTokenSource? pending = null;
        double[]? offsets = null;
        int version = 0;
        bool closed = false;
        (string Name, double[] Offsets)? result = null;

        // Format camera offsets for comparison in seconds.
        string Seconds(double value) =>
            value.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) + Labels.Translate("ui.CameraWizard.s", " s");

        // Describe synchronization while analysis is pending.
        string RunningText(int mode, int done) =>
            mode == 1
                ? Labels.Format("ui.CameraWizard.analyzing_audio_waveform_0_1", "Analyzing audio waveform: {0}/{1}", done, items.Length)
                : Labels.Format("ui.CameraWizard.syncing_0_1", "Syncing: {0}/{1}", done, items.Length);

        // Describe completed analysis for the selected sources.
        string DoneText(int mode) =>
            mode == 1
                ? Labels.Translate("ui.CameraWizard.audio_waveform_analysis_complete", "Audio waveform analysis complete")
                : Labels.Translate("ui.CameraWizard.sync_complete", "Sync complete");

        // Provide the cancellation label for the current wizard state.
        string CancelText(int mode) =>
            mode == 1
                ? Labels.Translate("ui.CameraWizard.analysis_may_take_a_while_click", "Analysis may take a while. Click Cancel or close the window to stop.")
                : Labels.Translate("ui.CameraWizard.click_cancel_or_close_the_window", "Click Cancel or close the window to stop.");

        // Recompute offsets after a synchronization mode change.
        async void Recalculate()
        {
            if (closed) return;
            int requestVersion = ++version;
            pending?.Cancel();
            var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            pending = request;
            var token = request.Token;
            offsets = null;
            create.IsEnabled = false;
            error.Text = "";
            progressPanel.IsVisible = false;
            for (int i = 0; i < items.Length; i++)
            {
                offsetViews[i].Text = "—";
                statusViews[i].Text = "";
            }
            int mode = sync.SelectedIndex;
            if (mode is < 0 or > 2)
            {
                if (ReferenceEquals(pending, request)) pending = null;
                request.Dispose();
                return;
            }

            var states = new byte[items.Length];
            int completed = 0;
            bool active = true;
            for (int i = 0; i < items.Length; i++)
                statusViews[i].Text = Labels.Translate("ui.CameraWizard.waiting", "Waiting");
            progressBar.Maximum = Math.Max(1, items.Length);
            progressBar.Value = 0;
            progressText.Text = RunningText(mode, 0);
            cancelHint.Text = CancelText(mode);
            cancelHint.IsVisible = true;
            progressPanel.IsVisible = true;

            // Publish analysis progress to the wizard controls.
            void ApplyProgress((int Index, bool Done) update)
            {
                if (!active || closed || requestVersion != version || token.IsCancellationRequested) return;
                int index = update.Index;
                if (index < 0 || index >= items.Length) return;
                if (update.Done)
                {
                    if (states[index] == 2) return;
                    states[index] = 2;
                    completed++;
                    statusViews[index].Text = Labels.Translate("ui.CameraWizard.done", "Done");
                    progressBar.Value = completed;
                    progressText.Text = RunningText(mode, completed);
                }
                else if (states[index] == 0)
                {
                    states[index] = 1;
                    statusViews[index].Text = Labels.Translate("ui.CameraWizard.analyzing", "Analyzing");
                }
            }

            var progress = new Progress<(int Index, bool Done)>(ApplyProgress);
            try
            {
                var computed = await CameraOffsets(items, mode, token, progress);
                if (closed || requestVersion != version || token.IsCancellationRequested) return;
                if (computed.Length != items.Length || computed.Any(value => !double.IsFinite(value)))
                    throw new InvalidOperationException(Labels.Translate("ui.CameraWizard.could_not_calculate_valid_sync_offsets", "Could not calculate valid sync offsets."));
                active = false;
                for (int i = 0; i < items.Length; i++)
                {
                    statusViews[i].Text = Labels.Translate("ui.CameraWizard.done", "Done");
                    offsetViews[i].Text = Seconds(computed[i]);
                }
                progressBar.Value = items.Length;
                progressText.Text = DoneText(mode);
                cancelHint.IsVisible = false;
                offsets = computed;
                create.IsEnabled = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                active = false;
            }
            catch (Exception ex)
            {
                active = false;
                if (closed || requestVersion != version || token.IsCancellationRequested) return;
                offsets = null;
                for (int i = 0; i < items.Length; i++)
                {
                    statusViews[i].Text = "";
                    offsetViews[i].Text = "—";
                }
                progressPanel.IsVisible = false;
                error.Text = ex.Message;
            }
            finally
            {
                active = false;
                if (ReferenceEquals(pending, request)) pending = null;
                request.Dispose();
            }
        }

        sync.SelectionChanged += (_, _) => Recalculate();
        dialog.Opened += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
            Recalculate();
        };
        dialog.Closed += (_, _) =>
        {
            closed = true;
            version++;
            lifetime.Cancel();
            pending?.Cancel();
        };
        create.Click += (_, _) =>
        {
            if (!create.IsEnabled || offsets is not { } calculated) return;
            var value = name.Text?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                error.Text = Labels.Translate("ui.CameraWizard.enter_a_name", "Enter a name.");
                name.Focus();
                return;
            }
            result = (value, calculated.ToArray());
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        try
        {
            await dialog.ShowDialog(this);
            return result;
        }
        finally
        {
            closed = true;
            version++;
            lifetime.Cancel();
            lifetime.Dispose();
        }
    }
}
