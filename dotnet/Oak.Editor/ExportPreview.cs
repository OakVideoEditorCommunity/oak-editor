using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // This monitor reads the sequence directly. It never seeks the editor's
    // viewer, changes its proxy choice, or opens a second audio transport.
    /// <summary>Prepare a preview surface for export settings.</summary>
    private void BindExportPreview(Oak.Views.SequenceExportView dialog, Sequence seq, ComboBox format, CheckBox captions)
    {
        var project = document;
        var rate = seq.FrameRate;
        long count = FrameTime.Count(project.Length(seq.Id), rate);
        long last = Math.Max(0, count - 1);
        double scale = Math.Min(1, Math.Min(960d / seq.Width, 540d / seq.Height));
        int width = Math.Max(1, (int)Math.Round(seq.Width * scale));
        int height = Math.Max(1, (int)Math.Round(seq.Height * scale));
        dialog.PreviewName.Text = seq.Name;
        ToolTip.SetTip(dialog.PreviewName, seq.Name);
        var image = dialog.PreviewImage;
        var message = dialog.PreviewMessage;
        var scrub = dialog.Scrub;
        dialog.TrackOverview.BindSequence(document.Tracks(seq.Id), rate, count, scrub);
        scrub.Maximum = last;
        scrub.Value = Math.Clamp(sequenceViewer.Position, 0, last);
        scrub.LargeChange = Math.Max(1, Math.Round((double)rate.Numerator / rate.Denominator));
        var clock = dialog.PreviewTime;
        dialog.DurationLabel.Text = Timecode.Format(count, rate);
        dialog.SourceFormat.Text = $"{seq.Width} × {seq.Height}   ·   {(double)rate.Numerator / rate.Denominator:0.###} fps   ·   " +
            (seq.Interlaced ? Labels.Translate("ui.ExportPreview.interlaced", "Interlaced") : Labels.Translate("ui.ExportPreview.progressive", "Progressive"));
        var note = dialog.PreviewNote;

        bool opened = false;
        CancellationTokenSource? request = null;
        // Swap preview resources when a newer frame arrives.
        void Replace(WriteableBitmap? next)
        {
            var previous = image.Source as WriteableBitmap;
            image.Source = next;
            previous?.Dispose();
        }

        // Coalesce preview seeks and ignore superseded results.
        async Task Draw(long frame, CancellationTokenSource current)
        {
            using (current)
            {
                var token = current.Token;
                try
                {
                    // Coalesce drag events before entering the native render lock.
                    await Task.Delay(75, token);
                    token.ThrowIfCancellationRequested();
                    var time = new Rational(checked(frame * rate.Denominator), rate.Numerator);
                    var result = await project.RenderAsync(seq.Id, time, width, height, token);
                    if (result.IsPq)
                        result = await Task.Run(() => EditorSession.MapToSdr(result, new float[result.Pixels.Length]), token);
                    token.ThrowIfCancellationRequested();
                    Replace(ThumbnailLayer.Create(result));
                    message.Text = null;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error)
                {
                    if (!token.IsCancellationRequested)
                    {
                        Replace(null);
                        message.Text = Labels.Translate("ui.ExportPreview.frame_unavailable", "Frame unavailable");
                        Console.Error.WriteLine(error.Message);
                    }
                }
                // A newer seek can already own the cancellation slot when this draw finishes.
                finally { if (request == current) request = null; }
            }
        }

        // Explain how the SDR preview relates to caption burn-in.
        void Describe()
        {
            note.Text = captions.IsChecked == true
                ? Labels.Translate("ui.ExportPreview.sdr_preview_visible_captions_will_be", "SDR preview · Visible captions will be burned in")
                : Labels.Translate("ui.ExportPreview.sdr_sequence_preview_captions_shown_here", "SDR sequence preview · Captions shown here will not be burned into the output");
        }
        // Request an updated preview for the current settings.
        void RefreshPreview()
        {
            if (!opened) return;
            request?.Cancel();
            bool wave = format.SelectedIndex == 2;
            dialog.TrackOverview.IsEnabled = !wave;
            scrub.IsEnabled = !wave && last > 0;
            scrub.IsVisible = dialog.PreviewTimes.IsVisible = !wave;
            if (wave || count == 0)
            {
                Replace(null);
                message.Text = wave ? Labels.Translate("ui.ExportPreview.audio_only", "Audio only") : Labels.Translate("ui.ExportPreview.empty_sequence", "Empty sequence");
                note.Text = wave ? Labels.Translate("ui.ExportPreview.duration", "Duration ") + dialog.DurationLabel.Text : "";
                return;
            }
            Describe();
            long frame = (long)Math.Round(scrub.Value);
            clock.Text = Timecode.Format(frame, rate);
            if (image.Source == null) message.Text = Labels.Translate("ui.ExportPreview.loading_preview", "Loading preview…");
            request = new CancellationTokenSource();
            _ = Draw(frame, request);
        }

        scrub.ValueChanged += (_, _) => RefreshPreview();
        format.SelectionChanged += (_, _) => RefreshPreview();
        captions.IsCheckedChanged += (_, _) => { if (format.SelectedIndex != 2 && count > 0) Describe(); };
        dialog.AttachedToVisualTree += (_, _) => { opened = true; RefreshPreview(); };
        dialog.DetachedFromVisualTree += (_, _) =>
        {
            opened = false;
            request?.Cancel();
            Replace(null);
        };
    }
}
