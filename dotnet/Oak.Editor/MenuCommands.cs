using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Oak.Application;
using Quercus;

internal sealed partial class TimelineView
{
    internal bool IsClipButton(Button button) => clipButtons.ContainsValue(button);
    internal void ToggleSnap() => magnet.IsChecked = magnet.IsChecked != true;
    internal void ResizeTracks(int delta)
    {
        if (drag != null) return;
        RowHeight = Math.Clamp(RowHeight + delta, 54, 198);
        Load(loaded, snapshot, duration, captions);
    }

    private (double Scale, double X)? beforeFit;
    internal void ToggleFit()
    {
        if (drag != null || scroll.Viewport.Width <= 0 || X(duration) <= 0) return;
        if (beforeFit is { } prior)
        {
            beforeFit = null;
            pixelsPerSecond = prior.Scale;
            Load(loaded, snapshot, duration, captions);
            scroll.UpdateLayout();
            scroll.Offset = new(prior.X, scroll.Offset.Y);
        }
        else
        {
            beforeFit = (pixelsPerSecond, scroll.Offset.X);
            Zoom(Math.Max(1, scroll.Viewport.Width - 8) / X(duration), 0);
            scroll.Offset = new(0, scroll.Offset.Y);
        }
    }

    internal void SelectAfter() => SelectSide(true);
    internal void SelectBefore() => SelectSide(false);

    private void SelectSide(bool after)
    {
        if (drag != null || cueDrag != null || loaded == null) return;
        SelectClips(false);
        // Match the Rust timeline: the start determines the side, including
        // for a clip that spans the playhead. No clip belongs to both sides.
        foreach (var track in snapshot.Where(t => targets.Contains(t.Id) && !t.Locked))
        {
            if (track.Media == TrackMedia.Subtitle)
            {
                if (CueLocked(track.Index)) continue;
                foreach (var cue in captions!.Tracks[track.Index].Cues)
                    if ((cue.Start >= frame) == after) selectedCues.Add(cue.Id);
                continue;
            }
            foreach (var clip in track.Blocks)
                if (clip.IsClip && (FrameTime.Count(clip.Start, rate) >= frame) == after) selectedClips.Add(clip.Id);
        }
        PaintSelection();
        Focus();
    }
}

internal sealed partial class Workspace
{
    private static string Local(string zh, string en) =>
        Labels.Chinese ? zh : en;

    private Sequence ActiveSequence => selected ?? throw new InvalidOperationException(Labels.Select);

    private void AskValue(string caption, string initial, Action<string> submit)
    {
        var input = new TextBox { Text = initial };
        var apply = new Button { Content = Labels.Apply, IsDefault = true };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true };
        var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var dialog = new Window { Title = caption, Width = 380, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Spacing = 8, Margin = new Thickness(12),
                Children = { input, error, Row(apply, cancel) } } };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            try
            {
                var value = input.Text?.Trim();
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                submit(value);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        _ = dialog.ShowDialog(this);
    }

    private void RenameClip() => AskValue(Labels.Translate("ui.AssistantSessions.rename", "Rename"), "", s => RunClip(EditOperation.RenameBlocks, s));

    private void EditSpeed() => AskValue(Labels.SpeedTitle, "1",
        s => RunClip(EditOperation.SetClipsSpeed, speed: FrameTime.ParseSpeed(s, CultureInfo.CurrentCulture)));

    private void CopySelection(bool cut)
    {
        if (timeline.SelectedCues.Count != 0) { CopyWithCaptions(cut); return; }
        var seq = ActiveSequence;
        var ids = timeline.Selection();
        if (ids.Length == 0) return;
        document.CopyTimeline(seq.Id, ids);
        captionClipboard = null;
        if (cut) Change(() => document.DeleteSelection(seq.Id, ids, [], false));
    }

    private void PasteSelection(bool insert)
    {
        if (captionClipboard != null) { PasteCaption(insert: insert); return; }
        Change(() => document.PasteTimeline(ActiveSequence.Id, sequenceViewer.Position, insert, timeline.SelectedTrack));
    }

    private void RunClip(EditOperation operation, string name = "", double speed = 1)
    {
        var ids = timeline.Selection();
        if (ids.Length == 0) throw new InvalidOperationException(Labels.Select);
        Change(() => document.ClipCommand(ActiveSequence.Id, ids, operation, name, speed, preferences.TransitionSeconds));
    }

    private void MarkRange(bool? markIn)
    {
        var seq = ActiveSequence;
        var old = document.WorkArea(seq.Id);
        long start = old == null ? 0 : FrameTime.Count(old.Value.Start, seq.FrameRate);
        long end = FrameTime.Count(old?.End ?? document.Length(seq.Id), seq.FrameRate);
        long position = sequenceViewer.Position;
        if (markIn == true) { start = position; if (end <= start) end = checked(start + 1); }
        if (markIn == false) { end = checked(position + 1); if (start >= end) start = 0; }
        Change(() => document.WorkArea(seq.Id, SequenceTime(seq, start), SequenceTime(seq, end), markIn != null));
    }

    private void UseRange(bool first, bool delete)
    {
        var seq = ActiveSequence;
        if (!delete && document.WorkArea(seq.Id) == null) return;
        var area = document.WorkArea(seq.Id) ?? throw new InvalidOperationException(Labels.Translate("ui.MenuCommands.mark_a_range_first", "Mark a range first"));
        long start = FrameTime.Count(area.Start, seq.FrameRate);
        long end = FrameTime.Count(area.End, seq.FrameRate);
        if (delete) Change(() => document.DeleteTargetRange(seq.Id, start, end, !first, timeline.Targets));
        else sequenceViewer.Seek(first ? start : Math.Max(0, end - 1));
    }

    private void PlayMarked()
    {
        var seq = ActiveSequence;
        if (document.WorkArea(seq.Id) is not { } range)
        {
            sequenceViewer.TransportKey(Key.L);
            return;
        }
        sequenceViewer.PlayRange(FrameTime.Count(range.Start, seq.FrameRate), FrameTime.Count(range.End, seq.FrameRate));
    }

    private void ResetMark(bool first)
    {
        var seq = ActiveSequence;
        if (document.WorkArea(seq.Id) is not { } range) return;
        Change(() => document.WorkArea(seq.Id, first ? new Rational(0, 1) : range.Start,
            first ? range.End : document.Length(seq.Id), true));
    }

    private void SetMarker(bool add)
    {
        var seq = ActiveSequence;
        var time = SequenceTime(seq, sequenceViewer.Position);
        void Save(string? name) => Change(() => document.Marker(seq.Id, time, name));
        if (add) AskValue(Labels.Translate("ui.AssistantPanel.add_marker", "Add marker"), "", Save);
        else Save(null);
    }

    private void TrimAtPlayhead(bool head)
    {
        var ids = timeline.Selection();
        if (ids.Length == 0) throw new InvalidOperationException(Labels.Select);
        var plan = document.PlanTrim(ActiveSequence.Id, ids[0], head);
        if (ids.Except(plan.Moving.Select(b => b.Id)).Any())
            throw new InvalidOperationException(Labels.Translate("ui.MenuCommands.select_one_clip_or_a_linked", "Select one clip or a linked group"));
        long frame = sequenceViewer.Position;
        if (frame != plan.Original) Change(() => document.Trim(plan, frame));
    }

    private void Nudge(long frames)
    {
        var ids = timeline.Selection();
        var cues = timeline.SelectedCues;
        if (ids.Length == 0 && cues.Count == 0) return;
        var seq = ActiveSequence.Id;
        var plan = ids.Length == 0 ? null : document.PlanMove(seq, ids);
        if (plan != null && plan.Preview(frames, sequenceViewer.Position, 0) != frames) return;
        if (cues.Count == 0) { Change(() => document.Move(plan!, frames)); return; }
        var before = document.ReadCaptions(seq);
        var after = before.MoveCues(cues, frames, 0);
        if (plan == null) Change(() => document.ReplaceCaptions(seq, before, after));
        else Change(() => document.Move(plan, frames, null, (before, after)));
    }

    private void JumpCut(bool forward)
    {
        var seq = ActiveSequence;
        var position = sequenceViewer.Position;
        var tracks = document.Tracks(seq.Id).Where(t => timeline.Targets.Contains(t.Id)).ToArray();
        var cuts = tracks.SelectMany(t => t.Blocks)
            .Where(b => b.IsClip).SelectMany(b => new[] { b.Start, b.End })
            .Select(t => FrameTime.Count(t, seq.FrameRate));
        if (tracks.Any(t => t.Media == TrackMedia.Subtitle))
        {
            var captions = document.ReadCaptions(seq.Id);
            cuts = cuts.Concat(tracks.Where(t => t.Media == TrackMedia.Subtitle)
                .SelectMany(t => captions.Tracks[t.Index].Cues).SelectMany(c => new[] { c.Start, c.End }));
        }
        sequenceViewer.Seek(forward ? cuts.Where(t => t > position).DefaultIfEmpty(position).Min()
            : cuts.Where(t => t < position).DefaultIfEmpty(0).Max());
    }

    private Viewer? lastViewer;
    private Viewer PlaybackViewer => lastViewer == sourceViewer && sourceViewer.IsEffectivelyVisible
        ? sourceViewer : sequenceViewer;

    private void SetRange(Viewer viewer, bool? first, bool reset = false)
    {
        if (viewer == sourceViewer) viewer.MarkSource(first, reset);
        else if (selected != null)
        {
            if (reset && first.HasValue) ResetMark(first.Value);
            else MarkRange(first);
        }
    }

    private void NavigateRange(Viewer viewer, Key key)
    {
        if (viewer == sourceViewer) viewer.SourceRangeCommand(key);
        else if (selected != null)
        {
            if (key == Key.Space) PlayMarked();
            else UseRange(key == Key.I, false);
        }
    }

    private void BindTransport(Control panel, Viewer viewer)
    {
        panel.GotFocus += (_, _) => lastViewer = viewer;
        // Handle transport keys before focused buttons and scroll viewers consume them.
        panel.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (picking || e.Handled || e.Source is TextBox or ComboBox or Slider ||
                TopLevel.GetTopLevel(panel)?.FocusManager?.GetFocusedElement() is TextBox or ComboBox or Slider ||
                (panel == viewer && viewer.EditingOverlay)) return;
            // On the timeline, Space always drives sequence playback even when
            // a clip, track-header or toolbar button has keyboard focus.
            if (panel != timeline && e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None &&
                e.Source is Button) return;
            if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.I or Key.O or Key.G)
            {
                e.Handled = true;
                Try(() => SetRange(viewer, e.Key == Key.G ? null : e.Key == Key.I));
                return;
            }
            if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.I or Key.O or Key.Space)
            {
                e.Handled = true;
                Try(() => NavigateRange(viewer, e.Key));
                return;
            }
            if (e.KeyModifiers == KeyModifiers.None && viewer.TransportKey(e.Key))
            {
                e.Handled = true;
                return;
            }
            if (viewer != sequenceViewer || selected == null) return;
            Action? run = (e.KeyModifiers, e.Key) switch
            {
                (KeyModifiers.None, Key.Up) => () => JumpCut(false),
                (KeyModifiers.None, Key.Down) => () => JumpCut(true),
                _ => null
            };
            if (run == null) return;
            e.Handled = true;
            Try(run);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void ExtendMenu(MenuItem file, MenuItem edit, MenuItem sequence, MenuItem playback,
        MenuItem view, MenuItem windows, MenuItem tools)
    {
        void Add(MenuItem group, string key, string zh, string en, Action action, string? shortcut = null)
        {
            var item = Item(Labels.Translate(key, Local(zh, en)), action, shortcut);
            var entry = Shortcuts.Registry.FirstOrDefault(a => a.Keys.Length == 0 && a.Translation == key);
            if (entry != null) BindCommand(entry.Id, item);
            group.Items.Add(item);
        }
        file.Items.Insert(file.Items.Count - 2, Item(Labels.Translate("ui.MediaBrowser.project_properties", "Project properties"), EditProjectSettings, "Shift+F10"));
        string folder = Labels.Translate("ui.MediaBrowser.new_folder", "New folder");
        file.Items.Insert(2, BindCommand("newfolder", Item(folder, NewBinFolder)));
        edit.Items.Add(new Separator());
        Add(edit, "menu.edit.cut", "剪切", "Cut", () => CopySelection(true), "Ctrl+X");
        Add(edit, "menu.edit.copy", "复制", "Copy", () => CopySelection(false), "Ctrl+C");
        Add(edit, "menu.edit.paste", "粘贴", "Paste", () => PasteSelection(false), "Ctrl+V");
        Add(edit, "menu.edit.paste_insert", "插入粘贴", "Paste insert", () => PasteSelection(true), "Ctrl+Shift+V");
        Add(edit, "menu.edit.duplicate", "创建副本", "Duplicate", () => RunClip(EditOperation.DuplicateClips), "Ctrl+D");
        Add(edit, "menu.edit.rename", "重命名", "Rename", RenameClip, "F2");
        Add(edit, "menu.edit.ripple_delete", "波纹删除", "Ripple delete", () => timeline.DeleteSelection(true), "Shift+Delete");
        Add(edit, "timeline.context.select_before_playhead", "选择播放头前的所有片段", "Select before playhead", timeline.SelectBefore, "Shift+B");
        Add(edit, "menu.edit.select_after_playhead", "选择播放头后的片段", "Select after playhead", timeline.SelectAfter, "Shift+A");
        Add(edit, "menu.edit.split", "在播放头处切割", "Split at playhead", SplitTargets, "Ctrl+K");
        Add(edit, "menu.edit.speed_duration", "速度", "Speed", EditSpeed, "Ctrl+R");
        Add(edit, "menu.edit.default_transition", "默认转场", "Default transition", () => RunClip(EditOperation.AddDefaultTransition), "Ctrl+Shift+D");
        Add(edit, "menu.edit.nudge_left", "左移一帧", "Nudge left", () => Nudge(-1), "Alt+Left");
        Add(edit, "menu.edit.nudge_right", "右移一帧", "Nudge right", () => Nudge(1), "Alt+Right");
        Add(edit, "menu.edit.nest", "嵌套", "Nest", () => RunClip(EditOperation.NestClips));
        edit.Items.Add(new Separator());
        Add(edit, "menu.edit.move_in_to_playhead", "将片段起点修剪到播放头", "Trim in to playhead", () => TrimAtPlayhead(true), "OemOpenBrackets");
        Add(edit, "menu.edit.move_out_to_playhead", "将片段终点修剪到播放头", "Trim out to playhead", () => TrimAtPlayhead(false), "OemCloseBrackets");
        Add(edit, "menu.edit.set_in_point", "设置入点", "Mark in", () => SetRange(PlaybackViewer, true), "I");
        Add(edit, "menu.edit.set_out_point", "设置出点", "Mark out", () => SetRange(PlaybackViewer, false), "O");
        Add(edit, "menu.edit.reset_in", "重置入点", "Reset in", () => SetRange(PlaybackViewer, true, true));
        Add(edit, "menu.edit.reset_out", "重置出点", "Reset out", () => SetRange(PlaybackViewer, false, true));
        Add(edit, "menu.edit.clear_in_out", "清除入出点", "Clear in and out", () => SetRange(PlaybackViewer, null), "G");
        Add(edit, "menu.edit.delete_in_out", "删除入出点之间的内容", "Lift range", () => UseRange(true, true));
        Add(edit, "menu.edit.ripple_delete_in_out", "波纹删除入出点之间的内容", "Extract range", () => UseRange(false, true));
        Add(edit, "menu.edit.marker", "添加标记", "Add marker", () => SetMarker(true), "M");
        Add(playback, "menu.playback.shuttle_left", "后退一帧", "Shuttle back one frame", () => PlaybackViewer.TransportKey(Key.J), "J");
        Add(playback, "menu.playback.shuttle_stop", "暂停", "Pause", () => PlaybackViewer.Pause(), "K");
        Add(playback, "menu.playback.shuttle_right", "向前播放", "Play forward", () => PlaybackViewer.TransportKey(Key.L), "L");
        Add(playback, "menu.playback.play_in_to_out", "播放入点至出点", "Play in to out", () => NavigateRange(PlaybackViewer, Key.Space), "Shift+Space");
        var loop = Item(Labels.Translate("ui.MenuCommands.loop_playback", "Loop playback"), () => sequenceViewer.LoopPlayback = !sequenceViewer.LoopPlayback);
        loop.ToggleType = MenuItemToggleType.CheckBox;
        loop.IsChecked = sequenceViewer.LoopPlayback;
        loop.Click += (_, _) => loop.IsChecked = sequenceViewer.LoopPlayback;
        playback.Items.Add(BindCommand("loop", loop));
        Add(playback, "menu.playback.prev_cut", "上一个剪辑点", "Previous cut", () => JumpCut(false), "Up");
        Add(playback, "menu.playback.next_cut", "下一个剪辑点", "Next cut", () => JumpCut(true), "Down");
        Add(playback, "menu.playback.go_to_in", "转到入点", "Go to in", () => NavigateRange(PlaybackViewer, Key.I), "Shift+I");
        Add(playback, "menu.playback.go_to_out", "转到出点", "Go to out", () => NavigateRange(PlaybackViewer, Key.O), "Shift+O");
        Add(sequence, "menu.sequence.cache", "缓存序列", "Cache sequence", () => _ = CacheSequence(false));
        Add(sequence, "menu.sequence.cache_in_out", "缓存入出点范围", "Cache in/out", () => _ = CacheSequence(true));
        Add(sequence, "menu.sequence.cache_clear", "清除序列缓存", "Clear sequence cache", ClearCache);
        Add(sequence, "menu.sequence.remove_marker", "删除标记", "Remove marker", () => SetMarker(false));
        sequence.Items.Add(BindCommand("removetrack", Item(RemoveTrackLabel, () => AskRemoveTrack(timeline.SelectedTrack ??
            throw new InvalidOperationException(Labels.Translate("ui.MenuCommands.select_a_track_header_first", "Select a track header first"))))));
        Add(sequence, "menu.sequence.set_workarea", "从选区设置工作区", "Set work area from selection", WorkAreaFromSelection);
        Add(sequence, "menu.sequence.clear_workarea", "清除工作区", "Clear work area", () => MarkRange(null));
        Add(sequence, "menu.sequence.multicam_wizard", "多机位设置", "Multicam setup", () => left.Select(2));
        Add(sequence, "menu.sequence.subtitle_properties", "字幕属性", "Subtitle properties", () => right.Select(2));
        Add(sequence, "captions.convert", "文字转字幕", "Convert text to captions", ConvertTitleDialog);
        void Audio(string key, string zh, string en, Action<AudioChain> run) => Add(sequence, "menu.sequence.audio_" + key, zh, en, () =>
        {
            var chain = audioChain ?? throw new InvalidOperationException(Labels.Translate("ui.MenuCommands.select_an_audio_clip", "Select an audio clip"));
            ChangeAudio(() => run(chain));
        });
        foreach (int gain in new[] { 50, 100, 200 })
            Audio($"gain_{gain}", $"增益 {gain}%", $"Gain {gain}%", chain => document.SetClipGain(chain, gain / 100d));
        Audio("pan_left", "左声道", "Pan left", chain => document.SetClipPan(chain, -1));
        Audio("pan_center", "居中", "Pan center", chain => document.SetClipPan(chain, 0));
        Audio("pan_right", "右声道", "Pan right", chain => document.SetClipPan(chain, 1));
        Audio("fade_in", "淡入 0.5 秒", "Fade in 0.5 s", chain => document.SetClipFades(chain, new(1, 2), chain.FadeOut));
        Audio("fade_out", "淡出 0.5 秒", "Fade out 0.5 s", chain => document.SetClipFades(chain, chain.FadeIn, new(1, 2)));
        Audio("add_volume", "添加音量效果", "Add volume", chain => document.AppendAudio(chain, "org.olivevideoeditor.Olive.volume"));
        Audio("add_pan", "添加声像效果", "Add pan", chain => document.AppendAudio(chain, "org.olivevideoeditor.Olive.pan"));
        Add(sequence, "menu.sequence.audio_properties", "音频属性", "Audio properties", () => right.Select(0));
        Add(sequence, "menu.sequence.audio_normalize_loudness", "响度归一化…", "Normalize Loudness…", LoudnessDialog);
        windows.Items.Add(BindCommand("focusprogramviewer", Item(Labels.Timeline, () => center.FocusPanel(0))));
        Add(sequence, "avalonia.AddCaptionTrack", "新建字幕轨", "Add caption track", AddCaptionTrack, "Ctrl+Alt+C");
        Add(sequence, "captions.pasteOriginal", "按原时间粘贴字幕", "Paste caption at original time", () => PasteCaption(true), "Ctrl+Alt+V");
        Add(sequence, "captions.previousCue", "上一条字幕", "Previous caption", () => JumpCaption(false), "Alt+Up");
        Add(sequence, "captions.nextCue", "下一条字幕", "Next caption", () => JumpCaption(true), "Alt+Down");
        Add(sequence, "captions.title", "字幕轨道", "Caption tracks", () => right.Select(2));
        Add(sequence, "timeline.context.sync_source_time", "按源时间同步", "Sync by source time", () => _ = SynchronizeSelection(SyncMethod.SourceTime));
        Add(sequence, "timeline.context.sync_waveform_speed", "按波形和速度同步", "Sync by waveform and speed", () => _ = SynchronizeSelection(SyncMethod.WaveformAndSpeed));
        Add(windows, "menu.window.maximize_panel", "最大化面板", "Maximize panel", TogglePanel, "OemTilde");
        Add(windows, "menu.window.reset_layout", "重置默认布局", "Reset default layout", left.ResetGroups);
        Add(view, "menu.view.full_screen_viewer", "全屏序列查看器", "Full screen viewer", () =>
        {
            var viewer = (PlaybackViewer == sourceViewer ? left : center).FloatPanel(0);
            viewer.WindowState = WindowState.FullScreen;
            if (viewer.Tag == null)
            {
                viewer.Tag = true;
                viewer.KeyDown += (_, key) =>
                {
                    if (key.Key == Key.Escape) { key.Handled = true; viewer.Close(); }
                };
            }
        });
        Add(view, "menu.view.show_all", "显示完整时间轴", "Toggle show all", timeline.ToggleFit, "OemBackslash");
        Add(view, "menu.view.increase_track_height", "增大轨道高度", "Increase track height", () => timeline.ResizeTracks(18));
        Add(view, "menu.view.decrease_track_height", "减小轨道高度", "Decrease track height", () => timeline.ResizeTracks(-18));
        Add(edit, "menu.edit.insert", "波纹插入", "Ripple insert", () => EditSource(true), "OemComma");
        Add(edit, "menu.edit.overwrite", "覆盖插入", "Overwrite insert", () => EditSource(false), "OemPeriod");
        Add(edit, "menu.edit.ripple_to_in", "波纹修剪入点", "Ripple to in", () => PrecisionAtPlayhead(true, false), "Q");
        Add(edit, "menu.edit.ripple_to_out", "波纹修剪出点", "Ripple to out", () => PrecisionAtPlayhead(false, false), "W");
        Add(edit, "menu.edit.edit_to_in", "滚动入点", "Roll to in", () => PrecisionAtPlayhead(true, true), "Ctrl+Alt+Q");
        Add(edit, "menu.edit.edit_to_out", "滚动出点", "Roll to out", () => PrecisionAtPlayhead(false, true), "Ctrl+Alt+W");
        proxyPreview = Item(Labels.Translate("menu.tools.use_proxy", "Use proxy media"), ToggleProxyPreview);
        proxyPreview.ToggleType = MenuItemToggleType.CheckBox;
        proxyPreview.IsChecked = preferences.UseProxyMedia;
        tools.Items.Add(BindCommand("useproxymedia", proxyPreview));
        tools.Items.Add(Item(Labels.Translate("ui.MenuCommands.toggle_ready_proxies_on_footage", "Toggle ready proxies on footage"), ToggleProxies));
        var add = new MenuItem { Header = Labels.Translate("ui.MenuCommands.add", "Add") };
        tools.Items.Add(add);
        Add(add, "menu.tools.addable.subtitle", "添加字幕", "Add subtitle", StartCaption, "Ctrl+Shift+C");
        Add(add, "menu.tools.addable.title", "添加标题", "Add title", () => TextDialog(null, ""));
        foreach (var kind in Enum.GetValues<VideoGenerator>())
        {
            string id = kind == VideoGenerator.ColorBars ? "add:bars" : "add:" + kind.ToString().ToLowerInvariant();
            add.Items.Add(BindCommand(id, Item(GeneratorLabel(kind), () => TextDialog(null, "", kind))));
        }
        Add(add, "menu.tools.addable.tone", "测试音", "Test Tone", () => Pick(Operation.TestTone));
        Add(tools, "menu.tools.settings", "设置…", "Settings…", () => Preferences(false));
        Add(view, "menu.view.theme.dark", "深色主题", "Dark theme", () => SetLightTheme(false));
        Add(view, "menu.view.theme.light", "浅色主题", "Light theme", () => SetLightTheme(true));
        Add(view, "menu.view.preferences", "偏好设置", "Preferences", () => Preferences(false));
        view.Items.Add(BuildLanguageMenu());
    }
}
