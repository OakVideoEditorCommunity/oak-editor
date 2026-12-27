using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Oak.Application;

internal sealed partial class Workspace
{
    // Shared by first run and the caption dialog. No model network access
    // until the user explicitly asks for a download.
    /// <summary>Present model setup and local installation status.</summary>
    private Control SpeechSetup(Window owner, Action<bool> busyChanged, Action changed, SpeechDraft? draft = null)
    {
        var speech = SpeechService.Default;
        var paths = OakPaths.Current;
        // Resolve the current speech configuration.
        string Current() => draft?.Selected ?? speech.ModelPath;
        // Change the selected speech model.
        void SelectModel(string path)
        {
            if (draft != null) draft.Selected = path;
            else speech.Configure(path, speech.Language);
        }
        var choice = new ComboBox
        {
            Tag = "speech-weights",
            ItemsSource = new[] { "Whisper Base · 148 MB", "Whisper Large v3 Turbo Q5 · 574 MB" },
            SelectedIndex = Current() == SpeechDownload.Turbo.Destination(paths) ? 1 : 0,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };
        // Read the model selected in the setup dialog.
        SpeechDownload Selected() => choice.SelectedIndex == 1 ? SpeechDownload.Turbo : SpeechDownload.Base;
        var browse = new Button { Tag = "speech-browse", Content = Labels.Translate("ui.SpeechSetup.choose_local_model", "Choose local model…") };
        var download = new Button { Tag = "speech-download" };
        var cancel = new Button { Content = Labels.Discard, IsVisible = false };
        var progress = new ProgressBar { Maximum = 1, Height = 6, IsVisible = false };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var url = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Tag = "speech-url" };
        var destination = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Tag = "speech-path" };
        var active = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Tag = "speech-model" };
        var hint = SpeechAcceleration.Hint(Labels.Chinese, Labels.Packs);
        bool closed = false;
        CancellationTokenSource? running = null;

        // Refresh model availability and actions.
        void Refresh()
        {
            var model = Selected();
            url.Text = model.Url;
            destination.Text = model.Destination(paths);
            active.Text = File.Exists(Current()) ? Current() : Labels.Translate("ui.SpeechSetup.not_configured", "Not configured");
            bool installed = File.Exists(destination.Text);
            bool current = installed && Current() == destination.Text;
            download.Content = current ? (draft == null ? Labels.Translate("ui.SpeechSetup.in_use", "In use") : Labels.Translate("ui.SpeechSetup.selected", "Selected")) :
                installed ? Labels.Translate("ui.SpeechSetup.use_model", "Use model") :
                draft == null ? Labels.Translate("ui.SpeechSetup.download_and_use", "Download and use") : Labels.Translate("ui.SpeechSetup.download_and_select", "Download and select");
            download.IsEnabled = !current && running == null;
            choice.IsEnabled = browse.IsEnabled = running == null;
            cancel.IsVisible = progress.IsVisible = running != null;
        }
        choice.SelectionChanged += (_, _) => { status.Text = ""; Refresh(); };
        owner.Activated += (_, _) => { if (!closed && running == null) Refresh(); };
        owner.Closed += (_, _) => { closed = true; running?.Cancel(); };
        cancel.Click += (_, _) => running?.Cancel();
        browse.Click += async (_, _) =>
        {
            try
            {
                using var file = (await owner.StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = Labels.Translate("ui.SpeechSetup.select_a_trusted_whisper_ggml_model", "Select a trusted Whisper GGML model"),
                    FileTypeFilter = [new FilePickerFileType("GGML") { Patterns = ["*.bin", "*.BIN"] }]
                })).FirstOrDefault();
                if (closed || file == null) return;
                SelectModel(file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly));
                status.Text = "";
                Refresh();
                changed();
            }
            catch (Exception ex) { if (!closed) status.Text = ex.Message; }
        };
        download.Click += async (_, _) =>
        {
            if (running != null || closed) return;
            var model = Selected();
            using var request = new CancellationTokenSource();
            running = request;
            busyChanged(true);
            progress.Value = 0;
            Refresh();
            try
            {
                string path = model.Destination(paths);
                if (File.Exists(path)) SelectModel(path);
                else
                {
                    status.Text = Labels.Translate("ui.SpeechSetup.downloading_and_verifying", "Downloading and verifying…");
                    await speech.DownloadAsync(model, new Progress<double>(p =>
                    {
                        if (!closed && running == request) progress.Value = p;
                    }), request.Token, activate: draft == null);
                    if (!closed && draft != null) draft.Selected = path;
                }
                if (closed) return;
                status.Text = Labels.Translate("ui.SpeechSetup.model_ready", "Model ready");
                changed();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { status.Text = Labels.Cancelled; }
            catch (Exception ex)
            {
                status.Text = Labels.Translate("ui.SpeechSetup.download_or_verification_failed_see_manual", "Download or verification failed. See manual download below.") + " " + ex.Message;
            }
            finally
            {
                running = null;
                if (!closed) { Refresh(); busyChanged(false); }
            }
        };
        Refresh();
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Field(draft == null ? Labels.Translate("ui.SpeechSetup.current_model", "Current model") : Labels.Translate("ui.SpeechSetup.selected_model", "Selected model"), active), choice, Row(download, browse, cancel),
                progress, status,
                new Expander
                {
                    Tag = "speech-manual", Header = Labels.Translate("ui.SpeechSetup.manual_download_and_location", "Manual download and location"),
                    Content = new StackPanel { Spacing = 6, Children =
                    {
                        new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Labels.Translate("ui.SpeechSetup.copy_the_link_into_your_browser", "Copy the link into your browser. Save the file at the exact path below and choose Use model, or select any trusted local .bin file.") },
                        url, destination
                    } }
                },
                new SelectableTextBlock { Text = hint, IsVisible = hint != null, TextWrapping = TextWrapping.Wrap }
            }
        };
    }
}
