using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Quercus;

internal sealed partial class Workspace
{
    // Selecting R or opening this modal never starts an input stream. The
    // explicit start button and a local destination are both required.
    private void RecordDialog(ulong track, long at)
    {
        EnsureApplied();
        transport.Stop();
        var seq = ActiveSequence.Id;
        var lane = document.Tracks(seq).Single(t => t.Id == track && t.Media == TrackMedia.Audio && !t.Locked);
        var revision = document.Revision;
        var device = preferences.InputDevice;
        var source = device.Length == 0 ? Labels.Translate("ui.AudioPreferences.input_disabled", "Input disabled") : device;
        var dialog = new Window { Title = Labels.Translate("menu.tools.record", "Record"),
            Width = 480, Height = 230, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var start = new Button { Content = Labels.Translate("ui.RecordDialog.choose_file_and_start_recording", "Choose file and start recording") };
        var stop = new Button { Content = Labels.Translate("ui.RecordDialog.stop_and_insert", "Stop and insert"), IsEnabled = false };
        var discard = new Button { Content = Labels.Discard };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap };
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(16), Spacing = 12,
            Children = { new TextBlock { Text = $"A{lane.Index + 1} · {Labels.StartFrame} {at} · {source}",
                TextWrapping = TextWrapping.Wrap }, Row(start, stop, discard), info } } };
        start.Tag = "record-start";
        if (device.Length == 0)
        {
            start.IsEnabled = false;
            info.Text = Labels.Translate("ui.RecordDialog.select_an_input_device_in_preferences", "Select an input device in Preferences first.");
            stop.IsEnabled = true;
            stop.Content = Labels.Translate("ui.RecordDialog.audio_settings", "Audio settings");
            stop.Click += (_, _) => { dialog.Close(); Preferences(false, audioTab: true); };
            discard.Click += (_, _) => dialog.Close();
            _ = dialog.ShowDialog(this);
            return;
        }
        var cancel = new CancellationTokenSource();
        var finish = new CancellationTokenSource();
        bool busy = false;
        dialog.Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            if (finish.IsCancellationRequested) return;
            cancel.Cancel();
        };
        dialog.Closed += (_, _) => { cancel.Dispose(); finish.Dispose(); };
        discard.Click += (_, _) => dialog.Close();
        stop.Click += (_, _) =>
        {
            finish.Cancel();
            discard.IsEnabled = stop.IsEnabled = false;
        };
        start.Click += async (_, _) =>
        {
            busy = true;
            start.IsEnabled = false;
            Recording? take = null;
            try
            {
                using var file = await dialog.StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = Labels.Translate("ui.RecordDialog.new_recording", "New recording"),
                    SuggestedFileName = $"Oak-{DateTime.Now:yyyyMMdd-HHmmss}.wav", DefaultExtension = "wav", ShowOverwritePrompt = false,
                    FileTypeChoices = [new FilePickerFileType("WAV") { Patterns = ["*.wav"] }]
                });
                if (file == null || cancel.IsCancellationRequested) return;
                var path = file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
                var replacement = await ConfirmExportReplacement(path, dialog);
                info.Text = Labels.Translate("ui.RecordDialog.recording_discard_deletes_this_take", "Recording. Discard deletes this take.");
                stop.IsEnabled = true;
                take = await Recording.Start(path, device, finish.Token, cancel.Token, replacement);
                if (selected?.Id != seq || revision != document.Revision) throw new InvalidOperationException(Labels.Select);
                Change(() => document.PlaceRecording(seq, track, at, take));
                if (take.AtLimit) status.Text = Labels.Translate("ui.RecordDialog.recording_saved_at_the_1_gib", "Recording saved at the 1 GiB limit.") + " " + take.Path;
            }
            catch (OperationCanceledException) { info.Text = Labels.Cancelled; }
            catch (Exception ex)
            {
                if (take == null) info.Text = ex.Message;
                else status.Text = $"{ex.Message} · {take.Path}";
            }
            finally
            {
                busy = false;
                if (take != null || cancel.IsCancellationRequested) dialog.Close();
                else
                {
                    finish.Dispose();
                    finish = new();
                    stop.IsEnabled = false;
                    start.IsEnabled = discard.IsEnabled = true;
                }
            }
        };
        _ = dialog.ShowDialog(this);
    }
}
