using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private Button addTitle = null!;

    private void OpenComposition(string key)
    {
        SelectPage("effects");
        var model = effectsView!.Model;
        var index = model.FindScene(key);
        if (index < 0) throw new InvalidOperationException("Missing linked composition");
        while (model.Inside) model.ExitComp();
        model.SceneIndex = index;
    }

    /// <summary>Open the editor for the targeted title.</summary>
    private bool OpenTitle(ulong clip)
    {
        if (selected is not { } seq || !document.Tracks(seq.Id).Any(t =>
            t.Media == TrackMedia.Video && t.Blocks.Any(b => b.Id == clip))) return false;
        bool opened = false;
        Try(() =>
        {
            var view = document.Graph(seq.Id, clip);
            if (document.LinkedScene(view) is { } key)
            {
                var point = new Rational(checked(sequenceViewer.Position * seq.FrameRate.Denominator), seq.FrameRate.Numerator);
                Rational? local = null;
                if (!view.Locked)
                {
                    try { local = document.KeyframeTime(seq.Id, clip, point, true); }
                    catch (ArgumentOutOfRangeException) { /* The playhead is outside this clip. */ }
                }
                OpenComposition(key);
                var model = effectsView!.Model;
                if (local is { Denominator: > 0 } time)
                    model.Frame = (int)Math.Clamp(Math.Floor(time.Numerator * model.Fps / time.Denominator), 0, model.Count - 1);
                opened = true;
                return;
            }
            if (!view.Locked && document.Title(view) is { } title)
            {
                TextDialog(view, title.Text);
                opened = true;
            }
        });
        return opened;
    }

    /// <summary>Translate a generator kind for display.</summary>
    private string GeneratorLabel(VideoGenerator kind) => kind switch
    {
        VideoGenerator.Adjustment => Labels.Translate("timeline.context.add_adjustment_layer", Local("添加调整图层", "Add Adjustment Layer")),
        VideoGenerator.Empty => Labels.Translate("menu.tools.addable.empty", Local("空片段", "Empty Clip")),
        VideoGenerator.ColorBars => Labels.Translate("menu.tools.addable.bars", Local("彩条", "Color Bars")),
        VideoGenerator.Shape => Labels.Translate("menu.tools.addable.shape", Local("形状", "Shape")),
        VideoGenerator.Solid => Labels.Translate("menu.tools.addable.solid", Local("纯色", "Solid")),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // Titles and video generators share track selection and frame validation.
    /// <summary>Edit text content and style for a title clip.</summary>
    private void TextDialog(EffectGraph? view, string original, VideoGenerator? generator = null, ulong? target = null, long? at = null)
    {
        if (selected is not { } seq) return;
        EnsureApplied();
        transport.Stop();
        var caption = generator is { } kind ? GeneratorLabel(kind) : view == null ? Labels.AddTextClip : Labels.EditTextClip;
        var dialog = new Oak.Views.TextSettingsView { DataContext = new Oak.Views.DialogHeading(caption), Height = generator != null ? 225 : view == null ? 405 : 320 };
        var body = new TextBox { Tag = "title", Text = original, AcceptsReturn = true, MinHeight = 140,
            TextWrapping = TextWrapping.Wrap };
        var first = new TextBox { Width = 120, Text = (at ?? sequenceViewer.Position).ToString() };
        var duration = new TextBox { Width = 120, Text = generator == null ? "90" : EditorSession.GeneratorFrames(seq.FrameRate).ToString() };
        var lanes = document.Tracks(seq.Id).Where(t => t.Media == TrackMedia.Video && !t.Locked).ToArray();
        int index = target.HasValue ? Array.FindIndex(lanes, t => t.Id == target) + 1 : 0;
        if (target.HasValue && index == 0) throw new InvalidOperationException(Labels.Select);
        var lane = new ComboBox { ItemsSource = lanes.Select(t => $"V{t.Index + 1}").Prepend(Labels.NewVideo).ToArray(),
            SelectedIndex = index };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = Labels.Apply };
        var cancel = new Button { Content = Labels.Discard };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            try
            {
                if (selected?.Id != seq.Id) throw new InvalidOperationException(Labels.Select);
                var text = body.Text ?? "";
                if (generator == null && (string.IsNullOrWhiteSpace(text) || text.Contains('\0'))) throw new ArgumentException(Labels.InvalidTitle);
                if (view != null)
                {
                    if (text != original) Change(() => document.ReviseTitle(view, original, text));
                }
                else
                {
                    if (!long.TryParse(first.Text, out long start) || !long.TryParse(duration.Text, out long count) ||
                        start < 0 || count < 1 || start > int.MaxValue - count || lane.SelectedIndex < 0)
                        throw new ArgumentException(Labels.Translate("ui.TextDialog.enter_a_valid_start_frame_and", "Enter a valid start frame and duration and select a track."));
                    ulong? track = lane.SelectedIndex == 0 ? null : lanes[lane.SelectedIndex - 1].Id;
                    if (generator is { } source)
                        Change(() => document.PlaceGenerator(seq.Id, track, start, start + count, source));
                    else Change(() => document.PlaceTitle(seq.Id, track, start, start + count, text));
                    sequenceViewer.Seek(start);
                }
                dialog.Close();
            }
            catch (Exception e) { error.Text = e.Message; }
        };
        var content = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        if (view == null) content.Children.Add(Row(Field(Labels.StartFrame, first),
            Field(Labels.FrameCount, duration), Field(Labels.Tracks, lane)));
        if (generator == null) content.Children.Add(body);
        content.Children.Add(error);
        content.Children.Add(Row(apply, cancel));
        dialog.Scroller.Content = content;
        dialog.Opened += (_, _) => (generator == null ? body : duration).Focus();
        _ = dialog.ShowDialog(this);
    }

    /// <summary>Collect settings for title conversion.</summary>
    private void ConvertTitleDialog()
    {
        if (selected is not { } seq) return;
        EnsureApplied();
        transport.Stop();
        var ids = timeline.Selection();
        if (ids.Length == 0) { status.Text = Labels.Select; return; }
        var revision = document.Revision;
        var tracks = document.ReadCaptions(seq.Id).Tracks.Where(t => !t.Locked).ToArray();
        var target = new ComboBox { ItemsSource = tracks.Select(t => $"{t.Name} ({t.Language})")
            .Prepend(Labels.NewCaptionLane).ToArray(), SelectedIndex = 0 };
        var language = new TextBox { Text = "und", Width = 100 };
        target.SelectionChanged += (_, _) => language.IsEnabled = target.SelectedIndex == 0;
        var dialog = new Oak.Views.TextTargetView { DataContext = new Oak.Views.DialogHeading(Labels.ConvertTitles) };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = Labels.Apply };
        var cancel = new Button { Content = Labels.Discard };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            try
            {
                if (selected?.Id != seq.Id || revision != document.Revision || target.SelectedIndex < 0)
                    throw new InvalidOperationException(Labels.Select);
                Guid? track = target.SelectedIndex == 0 ? null : tracks[target.SelectedIndex - 1].Id;
                Change(() => document.ConvertTitles(seq.Id, ids, track, language.Text?.Trim() ?? ""));
                right.Select(2);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        dialog.Message3.Text = Labels.Format("ui.TextDialog.0_selected_use_static_text_without", "{0} selected. Use static text without effects on visible unlocked tracks. Originals will be disabled. Captions keep text and timing but lose styling.", ids.Length);
        dialog.Fields.Children.Insert(1, target);
        dialog.Fields.Children.Insert(2, Field(Labels.CaptionLanguage, language));
        dialog.Fields.Children.Insert(3, error);
        dialog.Fields.Children.Insert(4, Row(apply, cancel));
        _ = dialog.ShowDialog(this);
    }
}
