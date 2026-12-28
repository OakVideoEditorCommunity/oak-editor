using Avalonia;
using Avalonia.Controls;
using Quercus;
using Oak.Application;

internal sealed partial class Workspace
{
    private static string RemoveTrackLabel => Labels.Translate("ui.TimelineMenus.delete_track", "Delete track");

    /// <summary>Reconcile selection across timeline item kinds.</summary>
    private async Task SynchronizeSelection(SyncMethod method)
    {
        if (picking || selected is not { } seq) return;
        using var request = new CancellationTokenSource();
        copying = request;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            EnsureApplied();
            transport.Stop();
            status.Text = Labels.Translate("ui.TimelineMenus.synchronizing_clips_esc_to_cancel", "Synchronizing clips, Esc to cancel");
            long revision = document.Revision;
            var positions = await document.AnalyzeSync(seq.Id, timeline.Selection(), method, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (selected?.Id != seq.Id) throw new InvalidOperationException(Labels.Select);
            Change(() => document.Synchronize(seq.Id, revision, positions));
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            copying = null;
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

    /// <summary>Select eligible items preceding the playhead.</summary>
    private MenuItem SelectEarlier() => Item(Labels.Translate("timeline.context.select_before_playhead",
        Local("选择播放头前的所有片段", "Select before playhead")), timeline.SelectBefore, "Shift+B");
    /// <summary>Select eligible items following the playhead.</summary>
    private MenuItem SelectLater() => Item(Labels.Translate("menu.edit.select_after_playhead",
        Local("选择播放头后的所有片段", "Select after playhead")), timeline.SelectAfter, "Shift+A");

    /// <summary>Attach context actions for timeline tracks and clips.</summary>
    private void ConfigureTimelineMenus()
    {
        // Offer video track creation.
        MenuItem Video() => Item(Labels.NewVideo, () => AddTrack(TrackMedia.Video));
        // Offer audio track creation.
        MenuItem Audio() => Item(Labels.NewAudio, () => AddTrack(TrackMedia.Audio));
        // Offer subtitle track creation.
        MenuItem Caption() => Item(Labels.AddCaptionTrack, AddCaptionTrack);
        timeline.TrackMenu = track =>
        {
            var menu = new ContextMenu();
            if (track.Media == TrackMedia.Audio)
            {
                menu.Items.Add(Item(TrackAudioEffectsDialog.Text("timeline.context.track_audio_effects",
                    "轨道音频效果…", "Track Audio Effects…"), () => OpenTrackAudioEffects(track.Id)));
                menu.Items.Add(new Separator());
            }
            if (track.Media == TrackMedia.Video && !track.Locked)
                menu.Items.Add(Item(GeneratorLabel(VideoGenerator.Adjustment),
                    () => TextDialog(null, "", VideoGenerator.Adjustment, track.Id)));
            menu.Items.Add(Video());
            menu.Items.Add(Audio());
            menu.Items.Add(Caption());
            menu.Items.Add(new Separator());
            menu.Items.Add(SelectEarlier());
            menu.Items.Add(SelectLater());
            menu.Items.Add(Item(RemoveTrackLabel, () => AskRemoveTrack(track.Id)));
            return menu;
        };
        timeline.DropSurface.ContextMenu = new ContextMenu { Items = {
            Video(), Audio(), Caption(), Item(Labels.AddTextClip, () => TextDialog(null, "")),
            Item(GeneratorLabel(VideoGenerator.Adjustment), () => TextDialog(null, "", VideoGenerator.Adjustment)),
            Item(Labels.Translate("ui.CaptionCommands.paste", "Paste"), () => PasteSelection(false), "Ctrl+V"), new Separator(), SelectEarlier(), SelectLater() } };
        timeline.ClipMenu = target =>
        {
            var compose = Item(OakEffects.L.T("Create composition from clip"), () =>
            {
                var sequence = ActiveSequence;
                var block = document.Tracks(sequence.Id).SelectMany(t => t.Blocks).Single(b => b.Id == target);
                AskValue(OakEffects.L.T("New composition"), string.IsNullOrWhiteSpace(block.Name)
                    ? OakEffects.L.T("Untitled") : block.Name, name =>
                {
                    Change(() => document.CreateClipComposition(sequence, target, name));
                    SelectPage("effects");
                });
            });
            var transitions = new MenuItem { Header = Labels.Translate("transition.Add", Local("添加转场", "Add transition")) };
            var link = Item(Labels.Link, () => EditSelection(ClipAction.ToggleLinks));
            var keyframes = new MenuItem { Header = QuickKeyLabel };
            var restoreCameraAudio = Item(Labels.Translate("ui.TimelineMenus.restore_multicam_audio", "Restore multicam audio"),
                () => Change(() => document.RestoreCameraAudio(ActiveSequence.Id, timeline.Selection().ToArray())));
            restoreCameraAudio.IsVisible = false;
            var menu = new ContextMenu { Items = {
                Item(Labels.Inspector, () => right.Select(0)), Item(Labels.Nodes, () => center.Select(1)),
                Item(Labels.Translate("ui.AssistantSessions.rename", "Rename"), RenameClip, "F2"),
                Item(Labels.Translate("ui.TimelineMenus.speed", "Speed"), EditSpeed, "Ctrl+R"), transitions,
                Item(Labels.Translate("ui.CaptionCommands.cut", "Cut"), () => CopySelection(true), "Ctrl+X"),
                Item(Labels.Translate("ui.CaptionCommands.copy", "Copy"), () => CopySelection(false), "Ctrl+C"),
                Item(Labels.ToggleEnabled, () => EditSelection(ClipAction.ToggleEnabled)),
                link,
                Item(Labels.Translate("timeline.context.sync_source_time", "Sync by source time"), () => _ = SynchronizeSelection(SyncMethod.SourceTime)),
                Item(Labels.Translate("timeline.context.sync_waveform", "Sync by waveform"), () => _ = SynchronizeSelection(SyncMethod.Waveform), "Ctrl+Shift+W"),
                Item(Labels.Translate("timeline.context.sync_waveform_speed", "Sync by waveform and speed"), () => _ = SynchronizeSelection(SyncMethod.WaveformAndSpeed)),
                keyframes, restoreCameraAudio, compose, SelectEarlier(), SelectLater(),
                Item(Labels.DeleteClips, () => timeline.DeleteSelection()),
                Item(Labels.Translate("ui.TimelineMenus.ripple_delete", "Ripple delete"), () => timeline.DeleteSelection(true), "Shift+Delete")
            } };
            timeline.RegisterLinkItem(link);
            menu.Opening += (_, _) =>
            {
                timeline.RefreshLinkMenu();
                compose.IsVisible = document.Tracks(ActiveSequence.Id).SelectMany(t => t.Blocks)
                    .Any(b => b.Id == target && b.IsClip && b.FootageId is { } id && document.Sources.Any(s => s.Id == id));
                transitions.IsVisible = timeline.PrimaryClip is { } clipId && document.Tracks(ActiveSequence.Id)
                    .Any(t => t.Media == TrackMedia.Video && !t.Locked && t.Blocks.Any(b => b.Id == clipId));
                if (transitions.IsVisible && transitions.Items.Count == 0) PopulateTransitionMenu(transitions);
                keyframes.Items.Clear();
                if (inspectedClip is { } clip && timeline.Selection().Contains(clip))
                    foreach (var item in KeyframeItems()) keyframes.Items.Add(item);
                keyframes.IsEnabled = keyframes.Items.Count > 0;
                restoreCameraAudio.IsVisible = document.CanRestoreCameraAudio(ActiveSequence.Id, timeline.Selection().ToArray());
            };
            return menu;
        };
    }

    /// <summary>Confirm track removal before changing the sequence.</summary>
    private void AskRemoveTrack(ulong id)
    {
        var seq = ActiveSequence;
        var track = document.Tracks(seq.Id).Single(t => t.Id == id);
        var caption = track.Media == TrackMedia.Subtitle ? document.ReadCaptions(seq.Id).Tracks[track.Index] : null;
        if (track.Locked || caption?.Locked == true)
            throw new InvalidOperationException(Labels.Translate("ui.TimelineMenus.unlock_the_track_first", "Unlock the track first"));
        int count = caption?.Cues.Count ?? track.Blocks.Count;
        // Apply the chosen removal operation.
        void Remove() => Change(() => document.RemoveTrack(seq.Id, id));
        if (count == 0) { Remove(); return; }
        string name = (track.Media == TrackMedia.Video ? "V" : track.Media == TrackMedia.Audio ? "A" : "S") + (track.Index + 1);
        var yes = new Button { Content = RemoveTrackLabel };
        var no = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true };
        var prompt = new TextBlock { Text = Labels.Format("ui.TimelineMenus.delete_0_and_its_1_clips", "Delete {0} and its {1} clips?", name, count) };
        var dialog = new Oak.Views.TimelineConfirmationView { DataContext = new Oak.Views.DialogHeading(RemoveTrackLabel) };
        dialog.Fields.Children.Insert(0, prompt);
        dialog.Fields.Children.Insert(1, Row(no, yes));
        yes.Click += (_, _) => { dialog.Close(); Try(Remove); };
        no.Click += (_, _) => dialog.Close();
        _ = dialog.ShowDialog(this);
    }

    /// <summary>Set work area boundaries from the selected items.</summary>
    private void WorkAreaFromSelection()
    {
        var seq = ActiveSequence;
        var ids = timeline.Selection().ToHashSet();
        var blocks = document.Tracks(seq.Id).SelectMany(t => t.Blocks).Where(b => ids.Contains(b.Id)).ToArray();
        long first = blocks.Length == 0 ? sequenceViewer.Position : blocks.Min(b => FrameTime.Count(b.Start, seq.FrameRate));
        long end = blocks.Length == 0 ? checked(first + 1) : blocks.Max(b => FrameTime.Count(b.End, seq.FrameRate));
        Change(() => document.WorkArea(seq.Id, SequenceTime(seq, first), SequenceTime(seq, end), true));
    }
}
