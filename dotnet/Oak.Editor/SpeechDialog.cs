using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private sealed record SpeechSource(string Label, ulong Viewer, double Start, double Duration,
        ulong? Sequence, double CaptionOffset)
    {
        /// <summary>Display the transcription source in the selector.</summary>
        public override string ToString() => Label;
    }

    /// <summary>Configure speech analysis and review the resulting segments.</summary>
    private void SpeechDialog()
    {
        if (selected is not { } seq) return;
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        var project = document;
        var speech = SpeechService.Default;
        long openedRevision = project.Revision;

        // Convert source timing to seconds.
        static double Seconds(Rational time) => time.Denominator > 0
            ? (double)time.Numerator / time.Denominator : 0;
        ulong? primary = timeline.PrimaryClip;
        if (primary == null && timeline.Selection() is [ulong only]) primary = only;
        var clip = SpeechClipSource.Select(document.Tracks(seq.Id), primary,
            project.Sources.ToDictionary(item => item.Id), document.LinkedBlocks);
        IEnumerable<SpeechSource> selectedClip = clip is { } choice
            ? [new SpeechSource($"{Labels.Translate("ui.SpeechDialog.clip", "Clip")} · {choice.Name}",
                choice.Viewer, choice.Start, choice.Duration, seq.Id, choice.CaptionOffset)] : [];
        var sources = selectedClip.Concat(project.Sequences.Select(sequence => new SpeechSource(
                $"{Labels.Translate("ui.ExportQueueView.sequence", "Sequence")} · {sequence.Name}", sequence.Id, 0,
                Seconds(project.Length(sequence.Id)), sequence.Id, 0))
            .Concat(project.Sources.Where(source => source.HasAudio).Select(source =>
            {
                string name = Path.GetFileName(source.Path);
                if (name.Length == 0) name = $"{Labels.Translate("ui.AssistantPanel.media", "Media")} {source.Id}";
                string kind = source.Width > 0 ? Labels.Translate("ui.AssistantSetup.video", "Video") : Labels.Translate("ui.ExportDialogs.audio", "Audio");
                return new SpeechSource($"{kind} · {name}", source.Id, 0, Seconds(source.Length), null, 0);
            }))).ToArray();
        var source = new ComboBox
        {
            Tag = "speech-source", ItemsSource = sources,
            SelectedIndex = clip != null ? 0 : Math.Max(0, Array.FindIndex(sources, item => item.Sequence == seq.Id)),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        string[] codes = ["auto", "zh", "en", "ja", "ko", "fr", "de", "es", "ru", "pt", "it"];
        string[] names = [Labels.Translate("ui.SpeechDialog.automatic", "Automatic"), "中文", "English", "日本語", "한국어", "Français",
            "Deutsch", "Español", "Русский", "Português", "Italiano"];
        if (!codes.Contains(speech.Language)) { codes = [.. codes, speech.Language]; names = [.. names, speech.Language]; }
        var language = new ComboBox { ItemsSource = names, SelectedIndex = Array.IndexOf(codes, speech.Language),
            HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "speech-language" };
        var transcribe = new Button { Tag = "speech-transcribe", Content = Labels.Translate("ui.SpeechDialog.transcribe", "Transcribe"), IsDefault = true };
        var generate = new Button { Tag = "speech-generate", Content = Labels.Translate("ui.SpeechDialog.generate_caption_track", "Generate caption track") };
        var cancelWork = new Button { Tag = "speech-cancel", Content = Labels.Discard, IsEnabled = false };
        var close = new Button { Content = Labels.Translate("ui.ProjectBin.close", "Close"), IsCancel = true };
        var bar = new ProgressBar { Tag = "speech-progress", Minimum = 0, Maximum = 1, Height = 6 };
        var note = new TextBlock { Tag = "speech-status", TextWrapping = TextWrapping.Wrap };
        var error = new TextBlock { Tag = "speech-error", Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var search = new TextBox { Tag = "speech-search", PlaceholderText = Labels.Translate("ui.SpeechDialog.search_transcript_text_or_time", "Search transcript text or time") };
        var rows = new ListBox { Tag = "speech-results", Height = 230 };
        var dialog = new Oak.Views.SpeechView { DataContext = new Oak.Views.DialogHeading(Labels.Translate("ui.SpeechDialog.local_speech_transcription", "Local Speech Transcription")), Tag = "speech-dialog", MaxHeight = Math.Max(420, Bounds.Height - 40), Background = Panels.Surface };

        bool busy = false, closed = false;
        int runVersion = 0;
        CancellationTokenSource? operation = null;
        SpeechSegment[] transcript = [];
        SpeechSource? transcriptSource = null;
        long transcriptRevision = project.Revision;
        string transcriptLanguage = "und";

        // Check project, sequence and revision after asynchronous work.
        bool Current(long revision) => ReferenceEquals(document, project) && selected?.Id == seq.Id && project.Revision == revision;
        // Validate the target before applying transcript edits.
        void Check(long revision)
        {
            if (!Current(revision)) throw new InvalidOperationException(Labels.Translate("ui.SpeechDialog.the_project_or_active_sequence_changed", "The project or active sequence changed; reopen Speech Transcription."));
        }
        // Require the displayed transcript to match its source.
        bool ActiveTranscript() => transcriptSource is { } origin &&
            source.SelectedItem is SpeechSource choice && choice == origin;

        // Format a segment timestamp.
        static string Stamp(double seconds)
        {
            var time = TimeSpan.FromSeconds(seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}.{3:000}",
                (int)time.TotalHours, time.Minutes, time.Seconds, time.Milliseconds);
        }
        // Display the recognized text beside its start and end times.
        static string Label(SpeechSegment segment) => $"{Stamp(segment.Start)} – {Stamp(segment.End)}  {segment.Text}";
        // Convert segment timing to sequence frames.
        long Frame(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds < 0) throw new InvalidDataException(Labels.Translate("ui.SpeechDialog.the_transcript_contains_invalid_timing", "The transcript contains invalid timing."));
            return checked((long)Math.Round(seconds * seq.FrameRate.Numerator / seq.FrameRate.Denominator,
                MidpointRounding.AwayFromZero));
        }
        // Filter recognized segments by search text.
        void Filter()
        {
            string query = search.Text?.Trim() ?? "";
            rows.ItemsSource = transcript.Where(segment => query.Length == 0 ||
                    Label(segment).Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(segment => new ListBoxItem
                {
                    Tag = segment, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new TextBlock { Text = Label(segment), TextWrapping = TextWrapping.Wrap }
                }).ToArray();
        }
        bool configuring = false;
        Control setup = null!;
        setup = SpeechSetup(dialog, downloading => { configuring = downloading; Sync(); }, Sync);
        // Update available actions as transcription state changes.
        void Sync()
        {
            bool ready = speech.Ready;
            setup.IsEnabled = !busy;
            language.IsEnabled = ready && !busy && !configuring;
            source.IsEnabled = !busy && !configuring;
            transcribe.IsEnabled = !busy && !configuring && ready && source.SelectedItem is SpeechSource choice &&
                double.IsFinite(choice.Duration) && choice.Duration > 0;
            cancelWork.IsEnabled = busy;
            generate.IsEnabled = !busy && !configuring && transcript.Length > 0 && ActiveTranscript() && Current(transcriptRevision);
        }

        // Start transcription on the UI thread: ProjectDocument mixing belongs to it.
        // Run speech analysis for the chosen source.
        async Task Run(string message, Func<CancellationToken, IProgress<double>, Task> work)
        {
            if (busy || closed) return;
            busy = true;
            int version = ++runVersion;
            using var request = new CancellationTokenSource();
            operation = request;
            note.Text = message;
            error.Text = "";
            bar.Value = 0;
            Sync();
            var progress = new Progress<double>(value =>
            {
                if (closed || !busy || version != runVersion || !double.IsFinite(value)) return;
                bar.Value = Math.Clamp(value, 0, 1);
                note.Text = $"{message} {bar.Value.ToString("P0", CultureInfo.CurrentCulture)}";
            });
            try
            {
                await work(request.Token, progress);
                request.Token.ThrowIfCancellationRequested();
                if (!closed) bar.Value = 1;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                if (!closed) note.Text = Labels.Cancelled;
            }
            catch (Exception ex)
            {
                if (!closed) error.Text = ex.Message;
            }
            finally
            {
                if (ReferenceEquals(operation, request)) operation = null;
                busy = false;
                if (!closed) Sync();
            }
        }

        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedIndex < 0 || busy || !speech.Ready) return;
            string code = codes[language.SelectedIndex];
            if (speech.Language == code) return;
            try { speech.Configure(speech.ModelPath, code); }
            catch (Exception ex) { error.Text = ex.Message; language.SelectedIndex = Array.IndexOf(codes, speech.Language); }
        };
        transcribe.Click += async (_, _) =>
        {
            if (source.SelectedItem is not SpeechSource choice) return;
            if (!double.IsFinite(choice.Duration) || choice.Duration <= 0)
            {
                error.Text = Labels.Translate("ui.SpeechDialog.the_selected_source_has_no_valid", "The selected source has no valid duration.");
                return;
            }
            long revision = openedRevision;
            await Run(Labels.Translate("ui.SpeechDialog.transcribing", "Transcribing…"), async (cancel, progress) =>
            {
                Check(revision);
                var result = await speech.TranscribeAsync(project, choice.Viewer, choice.Start, choice.Duration, progress, cancel);
                Check(revision);
                cancel.ThrowIfCancellationRequested();
                transcript = result;
                transcriptSource = choice;
                transcriptRevision = revision;
                transcriptLanguage = speech.Language == "auto" ? "und" : speech.Language;
                if (closed) return;
                Filter();
                note.Text = result.Length == 0 ? Labels.Translate("ui.SpeechDialog.no_speech_detected", "No speech detected.") :
                    string.Format(CultureInfo.CurrentCulture, Labels.Translate("ui.SpeechDialog.transcribed_0_segments", "Transcribed {0} segments."), result.Length);
            });
        };
        search.TextChanged += (_, _) => Filter();
        source.SelectionChanged += (_, _) =>
        {
            transcript = [];
            transcriptSource = null;
            Filter();
            note.Text = "";
            Sync();
        };
        rows.SelectionChanged += (_, _) =>
        {
            if (rows.SelectedItem is not ListBoxItem { Tag: SpeechSegment segment } ||
                transcriptSource is not { } origin || !ActiveTranscript()) return;
            try
            {
                Check(transcriptRevision);
                sequenceViewer.Seek(Frame(segment.Start + origin.CaptionOffset));
                error.Text = "";
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        generate.Click += (_, _) =>
        {
            try
            {
                Check(transcriptRevision);
                if (transcript.Length == 0 || !ActiveTranscript() || transcriptSource is not { } origin)
                    throw new InvalidOperationException(Labels.Translate("ui.SpeechDialog.transcribe_the_selected_source_first", "Transcribe the selected source first."));
                var before = project.ReadCaptions(seq.Id);
                var after = before.AddTranscript($"{Labels.Translate("ui.SpeechDialog.speech", "Speech")} {before.Tracks.Count + 1}",
                    transcriptLanguage, transcript.Select(segment =>
                    {
                        long start = Frame(segment.Start + origin.CaptionOffset);
                        return (start, Math.Max(start + 1, Frame(segment.End + origin.CaptionOffset)), segment.Text);
                    }));
                Check(transcriptRevision);
                // One immutable replacement keeps the track and every cue in one undo step.
                Change(() => project.ReplaceCaptions(seq.Id, before, after));
                right.Select(2);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        cancelWork.Click += (_, _) =>
        {
            if (operation is not { IsCancellationRequested: false } request) return;
            note.Text = Labels.Translate("ui.SpeechDialog.cancelling", "Cancelling…");
            cancelWork.IsEnabled = false;
            request.Cancel();
        };
        close.Click += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => { closed = true; operation?.Cancel(); };
        dialog.Fields.Children.Insert(0, setup);
        dialog.Fields.Children.Insert(1, Field(Labels.Translate("ui.SpeechDialog.language", "Language"), language));
        dialog.Fields.Children.Insert(2, Field(Labels.Translate("ui.SpeechDialog.audio_source", "Audio source"), source));
        dialog.Fields.Children.Insert(3, Row(transcribe, generate, cancelWork, close));
        dialog.Fields.Children.Insert(4, bar);
        dialog.Fields.Children.Insert(5, note);
        dialog.Fields.Children.Insert(6, error);
        dialog.Fields.Children.Insert(7, search);
        dialog.Fields.Children.Insert(8, rows);
        Sync();
        _ = dialog.ShowDialog(this);
    }
}
