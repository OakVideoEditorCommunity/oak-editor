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
    private bool locatingMedia;

    /// <summary>Edit project options after stopping interactive playback.</summary>
    private void EditProjectSettings()
    {
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        var model = new Oak.Views.ProjectPropertiesModel(document.Settings);
        var dialog = new Oak.Views.ProjectPropertiesView { Background = Panels.Surface, DataContext = model };
        var sources = document.Sources;
        var sequences = document.Sequences;
        var settings = new PropertyDetails();
        var error = dialog.ErrorMessage;
        // Prefer the source filename in the mapping list.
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
        var locate = dialog.Locate;
        dialog.Fields.Children.Insert(0, settings);
        var sourceList = sources.ToList();
        var sourceItems = new List<string> { Labels.Translate("ui.ProjectSettings.select_a_source", "Select a source…") };
        sourceItems.AddRange(sourceList.Select(SourceLabel));
        var sourcePicker = dialog.SourcePicker;
        sourcePicker.ItemsSource = sourceItems;
        sourcePicker.SelectedIndex = 0;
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
                await LocateMedia(owner: dialog, feedback: error, refreshSources: () =>
                {
                    if (document == null) return;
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
        dialog.Fields.Children.Insert(dialog.Fields.Children.IndexOf(sourcePicker) + 1, sourceDetails);

        var sequenceList = sequences.ToList();
        var sequenceItems = new List<string> { Labels.Translate("ui.ProjectSettings.select_a_sequence", "Select a sequence…") };
        sequenceItems.AddRange(sequenceList.Select(sequence => sequence.Name));
        var sequencePicker = dialog.SequencePicker;
        sequencePicker.ItemsSource = sequenceItems;
        sequencePicker.SelectedIndex = 0;
        var sequenceDetails = new PropertyDetails();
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
        var editSequence = dialog.EditSequence;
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
        if (sequenceList.Count > 0)
            sequencePicker.SelectedIndex = 1 + Math.Max(0, sequenceList.FindIndex(s => s.Id == selection));
        dialog.Fields.Children.Insert(dialog.Fields.Children.IndexOf((Control)sequencePicker.Parent!) + 1, sequenceDetails);

        var submit = dialog.Confirm;
        var cancel = dialog.Dismiss;
        cancel.Click += (_, _) => dialog.Close();
        submit.Click += (_, _) =>
        {
            try
            {
                var next = model.BuildSettings();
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

    /// <summary>Propagate project path mappings to media resolution.</summary>
    private static void ApplyPathMappings()
    {
        EditorSession.SetPathMappings(JsonSerializer.Serialize(MediaPaths.Load(), MediaPathJson.Default.MediaPathMappingArray));
    }

    /// <summary>Locate a replacement for missing footage.</summary>
    private async Task LocateMedia(ulong? folderId = null, ulong? fileId = null,
        Window? owner = null, TextBlock? feedback = null, Action? refreshSources = null)
    {
        if (locatingMedia || windowClosed || document == null) return;
        locatingMedia = true;
        var original = document;
        bool relocated = false;
        try
        {
            var selected = document.Sources.AsEnumerable();
            if (folderId.HasValue)
            {
                var ids = document.BinEntries.Where(e => e.Parent == folderId).Select(e => e.Id).ToHashSet();
                selected = selected.Where(f => ids.Contains(f.Id));
            }
            if (fileId.HasValue) selected = selected.Where(f => f.Id == fileId);
            var sources = selected.ToArray();
            var missing = folderId is ulong id ? document.MissingCompositionMedia(id) : [];
            if (sources.Length == 0 && missing.Count == 0)
            {
                string message = folderId.HasValue
                    ? Local("当前目录没有素材", "No media in this folder")
                    : Labels.Translate("ui.ProjectSettings.no_media_to_locate", "There are no media files to locate.");
                if (feedback != null) feedback.Text = message;
                status.Text = message;
                return;
            }
            var title = Labels.Translate("ui.ProjectSettings.locate_media", "Locate media…");
            string source = fileId.HasValue ? sources.Single().Path : MediaPaths.CommonRoot(sources.Select(f => f.Path));
            if (string.IsNullOrEmpty(source) && missing.Count == 0) throw new IOException(Local("请逐个定位素材", "Locate each file separately"));
            var pickerOwner = owner ?? this;
            string target;
            if (fileId.HasValue)
            {
                using var file = (await pickerOwner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title })).FirstOrDefault();
                if (file == null || windowClosed || document == null || original != document) return;
                target = file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            }
            else
            {
                using var folder = (await pickerOwner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = source.Length > 0 ? title + " · " + source : title
                })).FirstOrDefault();
                if (folder == null || windowClosed || document == null || original != document) return;
                target = folder.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            }
            var found = new Dictionary<string, string>();
            foreach (var (key, hint) in missing)
                if (OakEffects.EffectsView.CollectedMedia(Path.Combine(target, "project.aep"), hint) is { } file)
                    found[key] = file;
            var matches = sources.Where(_ => source.Length > 0).Select(f => (f.Path, New: MediaPaths.Remap(f.Path, source, target)))
                .Where(pair => File.Exists(pair.New)).Distinct().ToArray();
            if (matches.Length == 0 && found.Count == 0) throw new IOException(Local("所选位置找不到匹配的素材", "No matching files at this location"));
            int total = matches.Length + found.Values.Distinct().Count();
            string locatedMessage = Local($"已定位 {total} 个文件", $"Located {total} files");
            transport.Stop();
            var mode = MediaPaths.RelocationMode(HasWriterLease, targetLibrary?.Remote == true, document.SavedPath);
            bool mutatesDocument = found.Count > 0 || mode != MediaRelocationMode.PathMapping;
            if (mutatesDocument && EditorSession.OpenFxEnabled)
            {
                await DrainPreview();
                if (windowClosed || document == null || original != document) return;
                mode = MediaPaths.RelocationMode(HasWriterLease, targetLibrary?.Remote == true, document.SavedPath);
            }
            if (found.Count > 0)
            {
                EnsureApplied();
                document.BindMissingCompositionMedia(folderId!.Value, found);
                relocated = true;
            }
            if (mode == MediaRelocationMode.PathMapping)
            {
                if (matches.Length > 0)
                {
                    MediaPaths.Save(MediaPaths.Load().Concat(matches.Select(m => new MediaPathMapping(m.Path, m.New))));
                    ApplyPathMappings();
                    relocated = true;
                }
                if (found.Count > 0)
                {
                    bool saved = await SaveLive();
                    if (windowClosed || document == null || original != document) return;
                    if (saved)
                    {
                        if (feedback != null) feedback.Text = "";
                        status.Text = locatedMessage;
                    }
                    else if (feedback != null) feedback.Text = status.Text ?? "";
                }
                else
                {
                    if (feedback != null) feedback.Text = "";
                    status.Text = locatedMessage;
                }
            }
            else
            {
                if (matches.Length > 0)
                {
                    EnsureApplied();
                    foreach (var m in matches) document.RelocatePathPrefix(m.Path, m.New);
                    relocated = true;
                }
                if (mode == MediaRelocationMode.LibraryCommit)
                {
                    bool saved = await SaveLive();
                    if (windowClosed || document == null || original != document) return;
                    if (saved)
                    {
                        if (feedback != null) feedback.Text = "";
                        status.Text = locatedMessage;
                    }
                    else if (feedback != null) feedback.Text = status.Text ?? "";
                }
                else if (mode == MediaRelocationMode.SaveCopy)
                {
                    document.Save();
                    if (feedback != null) feedback.Text = "";
                    status.Text = locatedMessage;
                }
                else
                {
                    string notice = Labels.Translate("ui.ProjectSettings.media_located_save_copy",
                        "Media paths updated. Save a copy to keep changes.");
                    if (feedback != null) feedback.Text = notice;
                    status.Text = notice;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (feedback != null) feedback.Text = Labels.Cancelled;
            status.Text = Labels.Cancelled;
        }
        catch (Exception ex)
        {
            if (feedback != null) feedback.Text = ex.Message;
            status.Text = ex.Message;
        }
        finally
        {
            locatingMedia = false;
            if (relocated && !windowClosed && document != null && original == document)
            {
                drawnDocument = null;
                timeline.Thumbnails.ClearImages();
                effectsView?.RefreshMediaPaths();
                scenePreview?.RefreshMediaPaths();
                refreshSources?.Invoke();
                if (sourceViewer.Id != null) sourceViewer.Seek(sourceViewer.Position);
                if (sequenceViewer.Id != null) sequenceViewer.Seek(sequenceViewer.Position);
                Refresh();
            }
        }
    }
}
