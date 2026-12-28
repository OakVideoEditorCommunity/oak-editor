using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Oak.Application;
using Quercus;
using System.Text.Json;

internal sealed partial class Workspace
{
    private void EditProjectSettings()
    {
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        var dialog = new Window { Title = Labels.Translate("ui.MediaBrowser.project_properties", "Project properties"), Width = 740, Height = 760,
            Background = Panels.Surface, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var current = document.Settings;
        var sources = document.Sources;
        var sequences = document.Sequences;
        var settings = new PropertyDetails { Margin = new Thickness(14) };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        void Add(string label, Control control) => settings.Children.Add(Field(label, control));
        ComboBox Choice(string name, string label, string[] values, string value)
        {
            var box = new ComboBox { Name = name, ItemsSource = values, SelectedIndex = Array.IndexOf(values, value),
                HorizontalAlignment = HorizontalAlignment.Stretch };
            Add(label, box);
            return box;
        }
        string SourceLabel(Footage source)
        {
            string name = Path.GetFileName(source.Path);
            return name.Length == 0
                ? FormattableString.Invariant($"{Labels.Translate("ui.ProjectSettings.source", "Source")} {source.Id}")
                : name;
        }

        settings.Section(Labels.Project);
        settings.Detail(Labels.Name, document.ProjectName);
        settings.Detail(Labels.Translate("ui.ProjectSettings.sources", "Sources"), sources.Count.ToString());
        settings.Detail(Labels.Translate("ui.ProjectSettings.sequences", "Sequences"), sequences.Count.ToString());

        settings.Section(Labels.Translate("ui.ProjectSettings.storage", "Storage"));
        if (HasWriterLease && targetLibrary is { } target)
        {
            settings.Detail(Labels.Translate("ui.ProjectSettings.type", "Type"), target.Remote
                ? Labels.Translate("ui.ProjectSettings.postgresql_library", "PostgreSQL library")
                : Labels.Translate("ui.ProjectSettings.sqlite_library", "SQLite library"));
            if (!target.Remote) settings.Detail(Labels.Translate("ui.NewProjectDialog.library", "Library"), target.Path);
            settings.Detail(Labels.Translate("ui.ProjectSettings.revision", "Revision"), liveRevision.Sequence.ToString());
        }
        else if (document.SavedPath is { } saved)
        {
            settings.Detail(Labels.Translate("ui.ProjectSettings.type", "Type"), Labels.Translate("ui.ProjectSettings.saved_copy", "Saved copy"));
            settings.Detail(Labels.Translate("ui.ProjectSettings.path", "Path"), saved);
        }
        else settings.Detail(Labels.Translate("ui.ProjectSettings.type", "Type"), Labels.WorkingCopy);

        settings.Section(Labels.Translate("ui.ProjectSettings.sources2", "Sources"));
        settings.Detail(Labels.Translate("ui.ProjectSettings.video_sources", "Video sources"),
            sources.Count(source => source.Width > 0 && source.Height > 0).ToString());
        settings.Detail(Labels.Translate("ui.ProjectSettings.audio_only_sources", "Audio-only sources"),
            sources.Count(source => source.HasAudio && (source.Width <= 0 || source.Height <= 0)).ToString());
        settings.Detail(Labels.Translate("ui.ProjectSettings.sources_with_audio", "Sources with audio"), sources.Count(source => source.HasAudio).ToString());
        var locate = new Button { Content = Labels.Translate("ui.ProjectSettings.locate_media", "Locate media…") };
        settings.Children.Add(locate);
        var sourceList = sources.ToList();
        var sourceItems = new List<string> { Labels.Translate("ui.ProjectSettings.select_a_source", "Select a source…") };
        sourceItems.AddRange(sourceList.Select(SourceLabel));
        var sourcePicker = new ComboBox
        {
            ItemsSource = sourceItems,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var sourceDetails = new PropertyDetails();
        void RefreshSourceDetails()
        {
            sourceDetails.Children.Clear();
            int index = sourcePicker.SelectedIndex - 1;
            if (index >= 0 && index < sourceList.Count) sourceDetails.AddSource(sourceList[index]);
        }
        sourcePicker.SelectionChanged += (_, _) => RefreshSourceDetails();
        locate.Click += async (_, _) =>
        {
            if (!locate.IsEnabled) return;
            locate.IsEnabled = false;
            try
            {
                await LocateMedia(dialog, error, () =>
                {
                    int selectedIndex = sourcePicker.SelectedIndex;
                    sourceList = document.Sources.ToList();
                    sourceItems = [Labels.Translate("ui.ProjectSettings.select_a_source", "Select a source…"),
                        .. sourceList.Select(SourceLabel)];
                    sourcePicker.ItemsSource = sourceItems;
                    sourcePicker.SelectedIndex = selectedIndex > 0 && selectedIndex < sourceItems.Count ? selectedIndex : 0;
                    RefreshSourceDetails();
                });
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                status.Text = ex.Message;
            }
            finally { locate.IsEnabled = true; }
        };
        settings.Children.Add(sourcePicker);
        settings.Children.Add(sourceDetails);

        settings.Section(Labels.SequenceMenu);
        var sequenceList = sequences.ToList();
        var sequenceItems = new List<string> { Labels.Translate("ui.ProjectSettings.select_a_sequence", "Select a sequence…") };
        sequenceItems.AddRange(sequenceList.Select(sequence => sequence.Name));
        var sequencePicker = new ComboBox
        {
            ItemsSource = sequenceItems,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var sequenceDetails = new PropertyDetails();
        sequencePicker.Tag = "project-sequence";
        // The native document belongs to the editor thread. Fetch only the
        // selected sequence, never enumerate project content on a pool thread.
        sequencePicker.SelectionChanged += (_, _) =>
        {
            sequenceDetails.Children.Clear();
            int index = sequencePicker.SelectedIndex - 1;
            if ((uint)index >= sequenceList.Count) return;
            var sequence = sequenceList[index];
            try
            {
                sequenceDetails.AddSequence(sequence, FrameTime.Count(document.Length(sequence.Id), sequence.FrameRate),
                    document.Tracks(sequence.Id), document.ReadCaptions(sequence.Id));
                error.Text = "";
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        var editSequence = new Button { Content = Labels.Translate("ui.ProjectSettings.sequence_properties", "Sequence properties…"), IsEnabled = false };
        editSequence.Click += (_, _) =>
        {
            int index = sequencePicker.SelectedIndex - 1;
            if ((uint)index >= sequenceList.Count) return;
            EditSequenceProperties(sequenceList[index], dialog, updated =>
            {
                sequenceList[index] = updated;
                sequenceItems[index + 1] = updated.Name;
                sequencePicker.ItemsSource = sequenceItems.ToArray();
                sequencePicker.SelectedIndex = index + 1;
            });
        };
        sequencePicker.SelectionChanged += (_, _) => editSequence.IsEnabled = sequencePicker.SelectedIndex > 0;
        var pickerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(editSequence, 1);
        pickerRow.Children.Add(sequencePicker);
        pickerRow.Children.Add(editSequence);
        settings.Children.Add(pickerRow);
        if (sequenceList.Count > 0)
            sequencePicker.SelectedIndex = 1 + Math.Max(0, sequenceList.FindIndex(s => s.Id == selection));
        settings.Children.Add(sequenceDetails);

        settings.Section(Labels.Translate("ui.ProjectSettings.colour_and_output", "Colour and output"));
        Add(Labels.Translate("ui.NewProjectDialog.working_space", "Working space"), new TextBlock { Text = "ACEScg" });
        var gamut = Choice("gamut", Labels.Translate("ui.ProjectSettings.output_gamut", "Output gamut"), ["srgb", "displayp3", "bt2020"], current.Gamut);
        var transfer = Choice("transfer", Labels.Translate("ui.ProjectSettings.output_transfer", "Output transfer"), ["srgb", "gamma22", "pq", "hlg"], current.Transfer);
        var config = new TextBox { Text = current.Config, PlaceholderText = Labels.Translate("ui.ProjectSettings.empty_for_bundled_config", "Empty for bundled config") };
        Add(Labels.Translate("ui.ProjectSettings.ocio_configuration_file", "OCIO configuration file"), config);

        settings.Section(Labels.Translate("ui.ProjectSettings.cache", "Cache"));
        string[] modes = [Labels.Translate("ui.ProjectSettings.default", "Default"), Labels.Translate("ui.ProjectSettings.beside_saved_copy", "Beside saved copy"), Labels.Translate("ui.ProjectSettings.custom_directory", "Custom directory")];
        var cache = Choice("cache", Labels.Translate("ui.ProjectSettings.cache_location", "Cache location"), modes, modes[Math.Clamp(current.CacheMode, 0, 2)]);
        var path = new TextBox { Text = current.CachePath, IsEnabled = cache.SelectedIndex == 2 };
        Add(Labels.Translate("ui.ProjectSettings.cache_directory", "Cache directory"), path);
        cache.SelectionChanged += (_, _) => path.IsEnabled = cache.SelectedIndex == 2;
        settings.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Labels.Translate("ui.ProjectSettings.apply_only_trusted_paths_confirm_external", "Apply only trusted paths. Confirm external OCIO and cache paths again after reopening. Project-relative caches use the default until a copy is saved.") });

        var submit = new Button { Content = Labels.Translate("ui.Cameras.ok", "OK"), IsDefault = true };
        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true };
        var footer = new StackPanel
        {
            Margin = new Thickness(14, 0, 14, 14),
            Spacing = 8,
            Children = { error, Row(submit, cancel) }
        };
        var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroll = new ScrollViewer { Content = settings };
        Grid.SetRow(footer, 1);
        content.Children.Add(scroll);
        content.Children.Add(footer);
        dialog.Content = content;
        cancel.Click += (_, _) => dialog.Close();
        submit.Click += (_, _) =>
        {
            try
            {
                static string Selected(ComboBox box) => box.SelectedItem as string ?? throw new InvalidOperationException(Labels.Select);
                var next = new ProjectSettings("acescg", Selected(gamut), Selected(transfer),
                    config.Text?.Trim() ?? "", cache.SelectedIndex, cache.SelectedIndex == 2 ? path.Text?.Trim() ?? "" : "");
                Change(() =>
                {
                    document.ApplySettings(next);
                    timeline.Thumbnails.ClearImages();
                });
                if (sourceViewer.Id != null) sourceViewer.Seek(sourceViewer.Position);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        _ = dialog.ShowDialog(this);
    }

    private static void ApplyPathMappings()
    {
        EditorSession.SetPathMappings(JsonSerializer.Serialize(MediaPaths.Load(), MediaPathJson.Default.MediaPathMappingArray));
    }

    private async Task LocateMedia(Window owner, TextBlock feedback, Action refreshSources)
    {
        if (windowClosed || document == null) return;
        bool relocated = false;
        try
        {
            var sources = document.Sources;
            string source = MediaPaths.CommonRoot(sources.Select(item => item.Path));
            if (source.Length == 0)
            {
                string message = Labels.Translate("ui.ProjectSettings.no_media_to_locate", "There are no media files to locate.");
                feedback.Text = message;
                status.Text = message;
                return;
            }
            using var folder = (await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Labels.Translate("ui.ProjectSettings.locate_media", "Locate media…")
            })).FirstOrDefault();
            if (folder == null || windowClosed || document == null) return;
            string target = folder.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            var mode = MediaPaths.RelocationMode(HasWriterLease, targetLibrary?.Remote == true, document.SavedPath);
            if (mode == MediaRelocationMode.PathMapping)
            {
                MediaPaths.Add(new MediaPathMapping(source, target));
                ApplyPathMappings();
                feedback.Text = "";
                relocated = true;
            }
            else
            {
                if (EditorSession.OpenFxEnabled)
                {
                    transport.Stop();
                    await DrainPreview();
                    if (windowClosed || document == null) return;
                }
                mode = MediaPaths.RelocationMode(HasWriterLease, targetLibrary?.Remote == true, document.SavedPath);
                if (mode == MediaRelocationMode.PathMapping)
                {
                    MediaPaths.Add(new MediaPathMapping(source, target));
                    ApplyPathMappings();
                    feedback.Text = "";
                    relocated = true;
                }
                else
                {
                    document.RelocatePathPrefix(source, target);
                    relocated = true;
                    if (mode == MediaRelocationMode.LibraryCommit)
                    {
                        bool saved = await SaveLive();
                        if (windowClosed || document == null) return;
                        feedback.Text = saved ? "" : status.Text ?? "";
                    }
                    else if (mode == MediaRelocationMode.SaveCopy)
                    {
                        document.Save();
                        feedback.Text = "";
                    }
                    else
                    {
                        string notice = Labels.Translate("ui.ProjectSettings.media_located_save_copy",
                            "Media paths updated. Save a copy to keep changes.");
                        feedback.Text = notice;
                        status.Text = notice;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            feedback.Text = Labels.Cancelled;
            status.Text = Labels.Cancelled;
        }
        catch (Exception ex)
        {
            feedback.Text = ex.Message;
            status.Text = ex.Message;
        }
        finally
        {
            if (relocated && !windowClosed && document != null)
            {
                refreshSources();
                if (sourceViewer.Id != null) sourceViewer.Seek(sourceViewer.Position);
                if (sequenceViewer.Id != null) sequenceViewer.Seek(sequenceViewer.Position);
                Refresh();
            }
        }
    }
}
