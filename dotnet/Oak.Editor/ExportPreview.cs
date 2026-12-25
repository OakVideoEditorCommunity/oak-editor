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
    private Control ExportPreview(Window dialog, Sequence seq, ComboBox format, CheckBox captions)
    {
        var project = document;
        var rate = seq.FrameRate;
        long count = FrameTime.Count(project.Length(seq.Id), rate);
        long last = Math.Max(0, count - 1);
        double scale = Math.Min(1, Math.Min(960d / seq.Width, 540d / seq.Height));
        int width = Math.Max(1, (int)Math.Round(seq.Width * scale));
        int height = Math.Max(1, (int)Math.Round(seq.Height * scale));
        var title = new TextBlock
        {
            Text = Labels.Translate("ui.ExportPreview.sequence_preview", "Sequence preview"),
            FontWeight = FontWeight.SemiBold, Foreground = Panels.Text
        };
        var name = new TextBlock
        {
            Text = seq.Name, Foreground = Panels.Muted, HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTip.SetTip(name, seq.Name);
        var header = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12, Children = { title, name } };
        Grid.SetColumn(name, 1);

        var image = new Image { Tag = "export-preview-image", Stretch = Stretch.Uniform };
        var message = new TextBlock
        {
            Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16)
        };
        var screen = new Border
        {
            Background = Brushes.Black, ClipToBounds = true,
            Child = new Grid { Children = { image, message } }
        };
        var scrub = new Slider
        {
            Tag = "export-preview-slider", Maximum = last, Minimum = 0,
            Value = Math.Clamp(sequenceViewer.Position, 0, last),
            TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1,
            LargeChange = Math.Max(1, Math.Round((double)rate.Numerator / rate.Denominator))
        };
        AutomationProperties.SetName(scrub, Labels.Translate("ui.ExportPreview.preview_position", "Preview position"));
        var clock = new TextBlock { Tag = "export-preview-time", Foreground = Panels.Text };
        var duration = new TextBlock
        {
            Text = Timecode.Format(count, rate), Foreground = Panels.Muted, HorizontalAlignment = HorizontalAlignment.Right
        };
        var times = new Grid { ColumnDefinitions = new("*,Auto"), Children = { clock, duration } };
        Grid.SetColumn(duration, 1);
        var source = new TextBlock
        {
            Text = $"{seq.Width} × {seq.Height}   ·   {(double)rate.Numerator / rate.Denominator:0.###} fps   ·   " +
                (seq.Interlaced ? Labels.Translate("ui.ExportPreview.interlaced", "Interlaced") : Labels.Translate("ui.ExportPreview.progressive", "Progressive")),
            TextWrapping = TextWrapping.Wrap, Foreground = Panels.Text
        };
        var note = new TextBlock { Foreground = Panels.Muted, TextWrapping = TextWrapping.Wrap };
        var footer = new StackPanel { Spacing = 6, Children = { scrub, times, source, note } };
        var pane = new Grid
        {
            RowDefinitions = new("Auto,*,Auto"), RowSpacing = 12, Margin = new Thickness(16),
            Children = { header, screen, footer }
        };
        Grid.SetRow(screen, 1);
        Grid.SetRow(footer, 2);

        bool opened = false;
        CancellationTokenSource? request = null;
        void Replace(WriteableBitmap? next)
        {
            var previous = image.Source as WriteableBitmap;
            image.Source = next;
            previous?.Dispose();
        }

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
                finally { if (request == current) request = null; }
            }
        }

        void Describe()
        {
            note.Text = captions.IsChecked == true
                ? Labels.Translate("ui.ExportPreview.sdr_preview_visible_captions_will_be", "SDR preview · Visible captions will be burned in")
                : Labels.Translate("ui.ExportPreview.sdr_sequence_preview_captions_shown_here", "SDR sequence preview · Captions shown here will not be burned into the output");
        }
        void RefreshPreview()
        {
            if (!opened) return;
            request?.Cancel();
            bool wave = format.SelectedIndex == 2;
            scrub.IsEnabled = !wave && last > 0;
            scrub.IsVisible = times.IsVisible = !wave;
            if (wave || count == 0)
            {
                Replace(null);
                message.Text = wave ? Labels.Translate("ui.ExportPreview.audio_only", "Audio only") : Labels.Translate("ui.ExportPreview.empty_sequence", "Empty sequence");
                note.Text = wave ? Labels.Translate("ui.ExportPreview.duration", "Duration ") + duration.Text : "";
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
        dialog.Opened += (_, _) => { opened = true; RefreshPreview(); };
        dialog.Closed += (_, _) =>
        {
            opened = false;
            request?.Cancel();
            Replace(null);
        };
        return pane;
    }
}
