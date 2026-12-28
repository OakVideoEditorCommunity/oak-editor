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
        locate.Click += async (_, _) => await LocateMedia();
        var sourceList = sources.ToList();
        var sourceItems = new List<string> { Labels.Translate("ui.ProjectSettings.select_a_source", "Select a source…") };
        sourceItems.AddRange(sourceList.Select(SourceLabel));
        var sourcePicker = dialog.SourcePicker;
        sourcePicker.ItemsSource = sourceItems;
        sourcePicker.SelectedIndex = 0;
        var sourceDetails = new PropertyDetails();
        sourcePicker.SelectionChanged += (_, _) =>
        {
            sourceDetails.Children.Clear();
            int index = sourcePicker.SelectedIndex - 1;
            if (index >= 0 && index < sourceList.Count) sourceDetails.AddSource(sourceList[index]);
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
    private async Task LocateMedia(ulong? folderId = null, ulong? fileId = null)
    {
        try
        {
            var original = document;
            var selected = document.Sources.AsEnumerable();
            if (folderId.HasValue)
            {
                var ids = document.BinEntries.Where(e => e.Parent == folderId).Select(e => e.Id).ToHashSet();
                selected = selected.Where(f => ids.Contains(f.Id));
            }
            if (fileId.HasValue) selected = selected.Where(f => f.Id == fileId);
            var sources = selected.ToArray();
            var missing = folderId is ulong id ? document.MissingCompositionMedia(id) : [];
            if (sources.Length == 0 && missing.Count == 0) throw new InvalidOperationException(Local("当前目录没有素材", "No media in this folder"));
            var title = Labels.Translate("ui.ProjectSettings.locate_media", "Locate media…");
            string source = fileId.HasValue ? sources.Single().Path : MediaPaths.CommonRoot(sources.Select(f => f.Path));
            if (string.IsNullOrEmpty(source) && missing.Count == 0) throw new IOException(Local("请逐个定位素材", "Locate each file separately"));
            var target = fileId.HasValue
                ? (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title })).FirstOrDefault()?.TryGetLocalPath()
                : (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title + " · " + source })).FirstOrDefault()?.TryGetLocalPath();
            if (target == null || original != document) return;
            var found = new Dictionary<string,string>();
            foreach (var (key,hint) in missing)
                if (OakEffects.EffectsView.CollectedMedia(Path.Combine(target,"project.aep"),hint) is { } file)
                    found[key] = file;
            var matches = sources.Where(_ => source.Length > 0).Select(f => (f.Path, New: MediaPaths.Remap(f.Path, source, target)))
                .Where(pair => File.Exists(pair.New)).Distinct().ToArray();
            if (matches.Length == 0 && found.Count == 0) throw new IOException(Local("所选位置找不到匹配的素材", "No matching files at this location"));
            transport.Stop();
            if (found.Count > 0) document.BindMissingCompositionMedia(folderId!.Value,found);
            if (targetLibrary is { Remote: true })
            {
                MediaPaths.Save(MediaPaths.Load().Concat(matches.Select(m => new MediaPathMapping(m.Path, m.New))));
                ApplyPathMappings();
            }
            else
            {
                EnsureApplied();
                foreach (var m in matches) document.RelocatePathPrefix(m.Path, m.New);
                document.Save();
            }
            int total = matches.Length + found.Values.Distinct().Count();
            drawnDocument = null;
            timeline.Thumbnails.ClearImages();
            effectsView?.RefreshMediaPaths();
            scenePreview?.RefreshMediaPaths();
            if (sourceViewer.Id != null) sourceViewer.Seek(sourceViewer.Position);
            if (sequenceViewer.Id != null) sequenceViewer.Seek(sequenceViewer.Position);
            Refresh();
            status.Text = Local($"已定位 {total} 个文件", $"Located {total} files");
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }
}
