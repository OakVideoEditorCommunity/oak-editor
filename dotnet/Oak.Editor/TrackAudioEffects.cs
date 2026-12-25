using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed class TrackAudioEffectsDialog : Window
{
    private readonly IReadOnlyList<TimelineTrack> sequenceTracks;
    private readonly TrackAudioChain[] chains;
    private readonly TrackAudioDraft[] drafts;
    private readonly Action<IReadOnlyList<TrackAudioChanges>> commit;
    private readonly ComboBox trackPicker = new();
    private readonly ComboBox addPicker = new();
    private readonly Button addButton;
    private readonly StackPanel effectList = new() { Spacing = 10 };
    private readonly TextBlock error = new() { Foreground = Brushes.Salmon, TextWrapping = TextWrapping.Wrap };
    private readonly List<(int Row, string Id, TextBox Box)> inputs = [];
    private int active;
    private bool rendering;

    internal static string Text(string key, string zh, string en) => Labels.Translate(key, Labels.Chinese ? zh : en);

    internal TrackAudioEffectsDialog(IEnumerable<TimelineTrack> tracks, IEnumerable<TrackAudioChain> audioChains,
        ulong preferredTrack, Action<IReadOnlyList<TrackAudioChanges>> commit)
    {
        sequenceTracks = tracks.ToArray();
        chains = audioChains.ToArray();
        this.commit = commit;
        if (chains.Length == 0) throw new ArgumentException("No audio tracks", nameof(audioChains));
        drafts = chains.Select(chain => new TrackAudioDraft(chain.Sequence, chain.Track, chain.Locked,
            chain.Effects, sequenceTracks)).ToArray();
        active = Array.FindIndex(chains, chain => chain.Track == preferredTrack);
        if (active < 0) active = 0;

        Title = Text("track_audio.title", "轨道音频效果", "Track Audio Effects");
        Width = 640;
        Height = 660;
        MinWidth = 520;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        trackPicker.ItemsSource = chains.Select(TrackLabel).ToArray();
        trackPicker.SelectedIndex = active;
        trackPicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(trackPicker, Text("track_audio.track", "音频轨道", "Audio Track"));
        trackPicker.SelectionChanged += (_, _) => SelectTrack();

        addPicker.ItemsSource = AudioChain.Types.Select(EffectName).ToArray();
        addPicker.SelectedIndex = 0;
        addPicker.MinWidth = 220;
        addButton = new Button { Content = Text("track_audio.add_button", "添加", "Add") };
        addButton.Click += (_, _) => RunUi(() =>
        {
            CommitInputs();
            string type = AudioChain.Types.ElementAt(addPicker.SelectedIndex);
            drafts[active].Add(type);
            RenderEffects();
        });

        var ok = new Button { Content = Labels.Apply, IsDefault = true };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true };
        ok.Click += (_, _) => CommitAndClose();
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { cancel, ok }
        };
        addButton.IsEnabled = !drafts[active].Locked;

        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(error, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(error);
        var trackRow = Field(Text("track_audio.track", "音频轨道", "Audio Track"), trackPicker);
        DockPanel.SetDock(trackRow, Dock.Top);
        root.Children.Add(trackRow);
        var addRow = Field(Text("track_audio.add_effect", "添加效果", "Add Effect"),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { addPicker, addButton } });
        DockPanel.SetDock(addRow, Dock.Top);
        root.Children.Add(addRow);
        root.Children.Add(new ScrollViewer { Content = effectList, Margin = new Thickness(0, 10, 0, 0) });
        Content = root;
        RenderEffects();
    }

    private string TrackLabel(TrackAudioChain chain)
    {
        var track = sequenceTracks.Single(t => t.Id == chain.Track);
        string label = $"A{track.Index + 1}";
        return chain.Locked ? $"{label} ({Text("track_audio.locked_badge", "已锁定", "Locked")})" : label;
    }

    private static string EffectName(string type) => type.Split('.').Last() switch
    {
        "eq" => Text("track_audio.effect.eq", "三段均衡器", "3-Band EQ"),
        "limiter" => Text("track_audio.effect.limiter", "限制器", "Limiter"),
        "gate" => Text("track_audio.effect.gate", "噪声门", "Noise Gate"),
        "ducking" => Text("track_audio.effect.ducking", "闪避", "Ducking"),
        _ => Labels.AudioName(type)
    };

    private static Grid Field(string label, Control control)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { ColumnDefinitions = new("150,*"), ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(text);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private void SelectTrack()
    {
        if (rendering || trackPicker.SelectedIndex < 0 || trackPicker.SelectedIndex == active) return;
        try { CommitInputs(); }
        catch (Exception ex)
        {
            rendering = true;
            trackPicker.SelectedIndex = active;
            rendering = false;
            error.Text = ex.Message;
            return;
        }
        active = trackPicker.SelectedIndex;
        error.Text = "";
        RenderEffects();
    }

    private void RenderEffects()
    {
        rendering = true;
        try
        {
            inputs.Clear();
            effectList.Children.Clear();
            var draft = drafts[active];
            addButton.IsEnabled = !draft.Locked;
            addPicker.IsEnabled = !draft.Locked;
            if (draft.Locked)
                effectList.Children.Add(new TextBlock
                {
                    Text = Text("track_audio.locked_notice", "该音频轨道已锁定。请先解锁后再编辑其效果链。",
                        "This audio track is locked. Unlock it to edit its effect chain."),
                    Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap
                });
            if (draft.Rows.Count == 0)
                effectList.Children.Add(new TextBlock
                {
                    Text = Text("track_audio.empty_chain", "此轨道上没有效果。", "No effects on this track."),
                    Foreground = Brushes.Gray
                });
            for (int index = 0; index < draft.Rows.Count; index++) RenderEffect(draft, index);
        }
        finally { rendering = false; }
    }

    private void RenderEffect(TrackAudioDraft draft, int index)
    {
        var row = draft.Rows[index];
        var body = new StackPanel { Spacing = 7 };
        string title = row.Known ? EffectName(row.Type) : row.Type;
        if (draft.Locked)
            title += row.Enabled ? $" ({Text("track_audio.enabled", "已启用", "Enabled")})"
                : $" ({Text("track_audio.bypassed", "已旁通", "Bypassed")})";
        var enabled = new CheckBox { Content = title, IsChecked = row.Enabled, IsEnabled = !draft.Locked };
        AutomationProperties.SetName(enabled, title);
        enabled.IsCheckedChanged += (_, _) =>
        {
            if (!rendering) draft.SetEnabled(index, enabled.IsChecked == true);
        };
        var remove = new Button { Content = "×", IsEnabled = !draft.Locked, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(remove, Labels.DeleteEffect);
        remove.Click += (_, _) => RunUi(() =>
        {
            CommitInputs();
            draft.Remove(index);
            RenderEffects();
        });
        body.Children.Add(new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            Children = { enabled, remove }
        });
        Grid.SetColumn(remove, 1);

        if (!row.Known)
            body.Children.Add(new TextBlock
            {
                Text = Text("track_audio.unknown_effect", "未知效果（参数以只读方式保留）",
                    "Unknown effect (parameters preserved read-only)"), Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap
            });

        if (row.Type == AudioEffect.Ducking) RenderSidechain(draft, index, body);
        foreach (var control in AudioChain.Controls(row.Type))
        {
            string label = Labels.AudioParameter(row.Type, control.Id);
            var box = new TextBox
            {
                Text = row.Values[control.Id].ToString("R", CultureInfo.InvariantCulture),
                Width = 180, IsEnabled = !draft.Locked
            };
            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, FormattableString.Invariant($"{label} [{control.Minimum}, {control.Maximum}]"));
            inputs.Add((index, control.Id, box));
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                if (!rendering) RunUi(() => CommitInput(draft, index, control.Id, box));
            };
            box.LostFocus += (_, _) =>
            {
                if (!rendering) RunUi(() => CommitInput(draft, index, control.Id, box));
            };
            body.Children.Add(Field(label, box));
        }
        effectList.Children.Add(new Border
        {
            Child = body, Padding = new Thickness(10), BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4)
        });
    }

    private void RenderSidechain(TrackAudioDraft draft, int index, StackPanel body)
    {
        var row = draft.Rows[index];
        var options = draft.SidechainOptions(index);
        string OptionLabel(TrackAudioSidechainOption option)
        {
            if (!option.Track.HasValue) return Text("track_audio.sidechain_auto", "自动（兼容模式）", "Auto (Legacy)");
            if (option.Missing) return $"{Text("track_audio.sidechain_missing", "缺失轨道", "Missing track")} (#{option.Track.Value})";
            return $"A{option.Index + 1}";
        }
        var picker = new ComboBox
        {
            ItemsSource = options.Select(OptionLabel).ToArray(),
            SelectedIndex = options.Select((option, i) => (option, i)).Single(x => x.option.Track == row.SidechainTrack).i,
            IsEnabled = !draft.Locked
        };
        AutomationProperties.SetName(picker, Labels.Sidechain);
        picker.SelectionChanged += (_, _) =>
        {
            if (rendering || picker.SelectedIndex < 0) return;
            RunUi(() => draft.SetSidechain(index, options[picker.SelectedIndex].Track));
        };
        body.Children.Add(Field(Text("track_audio.sidechain_source", "侧链源轨道", "Sidechain Source"), picker));
    }

    private void CommitInput(int index)
    {
        if (index < 0 || index >= inputs.Count) return;
        var (row, id, box) = inputs[index];
        CommitInput(drafts[active], row, id, box);
    }

    private void CommitInput(TrackAudioDraft owner, int row, string id, TextBox box)
    {
        if (!ReferenceEquals(owner, drafts[active]) || inputs.All(input => !ReferenceEquals(input.Box, box))) return;
        double value = double.Parse(box.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
        owner.SetValue(row, id, value);
        error.Text = "";
    }

    private void CommitInputs()
    {
        for (int i = 0; i < inputs.Count; i++) CommitInput(i);
    }

    private void CommitAndClose()
    {
        RunUi(() =>
        {
            CommitInputs();
            var changes = new List<TrackAudioChanges>();
            for (int i = 0; i < drafts.Length; i++)
            {
                var edits = drafts[i].BuildEdits();
                if (edits.Count != 0) changes.Add(new(chains[i], edits));
            }
            if (changes.Count != 0) commit(changes);
            Close();
        });
    }

    private void RunUi(Action action)
    {
        try { action(); }
        catch (Exception ex) { error.Text = ex.Message; }
    }
}

internal sealed partial class Workspace
{
    internal TrackAudioEffectsDialog? OpenTrackAudioEffects(ulong preferredTrack)
    {
        var sequence = ActiveSequence;
        var tracks = document.Tracks(sequence.Id);
        var audio = tracks.Where(t => t.Media == TrackMedia.Audio).OrderBy(t => t.Index).ToArray();
        if (audio.Length == 0)
        {
            status.Text = TrackAudioEffectsDialog.Text("track_audio.no_audio_tracks",
                "当前序列中没有可用的音频轨道。", "No audio tracks available in the current sequence.");
            return null;
        }
        var chains = audio.Select(track => document.TrackAudioEffects(sequence.Id, track.Id)).ToArray();
        var dialog = new TrackAudioEffectsDialog(tracks, chains, preferredTrack,
            changes => ChangeAudio(() => document.CommitTrackAudioEffects(changes)));
        _ = dialog.ShowDialog(this);
        return dialog;
    }
}
