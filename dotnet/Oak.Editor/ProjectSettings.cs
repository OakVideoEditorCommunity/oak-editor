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
    private async Task LocateMedia()
    {
        var sources = document.Sources;
        string source = MediaPaths.CommonRoot(sources.Select(source => source.Path));
        if (source.Length == 0)
        {
            status.Text = Labels.Translate("ui.ProjectSettings.no_media_to_locate", "There are no media files to locate.");
            return;
        }
        var folder = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Labels.Translate("ui.ProjectSettings.locate_media", "Locate media…")
        })).FirstOrDefault();
        if (folder == null) return;
        string target = folder.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
        bool remote = HasWriterLease && targetLibrary is { Remote: true };
        if (remote)
        {
            MediaPaths.Add(new MediaPathMapping(source, target));
            ApplyPathMappings();
        }
        else
        {
            document.RelocatePathPrefix(source, target);
            document.Save();
        }
        if (sourceViewer.Id != null) sourceViewer.Seek(sourceViewer.Position);
        if (sequenceViewer.Id != null) sequenceViewer.Seek(sequenceViewer.Position);
        Refresh();
    }
}
