using System.Globalization;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Controls;
using Quercus;

internal sealed partial class Workspace
{
    private const string TitleMotionInput = "caption_motion_in";
    private (ulong Node, EffectParameter Field)? titleMotion;
    private bool CanApplyTitleMotion => graph is { Locked: false } && titleMotion is { Field.Keys.Count: 0 };
    private bool CanApplyCueMotion => inspectedClip == null && originalCue != null && cueEditor.IsEnabled;

    // The text generator owns motion. Editing this input keeps the title
    // editable without creating or targeting a separate subtitle track.
    /// <summary>Apply the chosen motion preset to a title.</summary>
    private void ApplyTitleMotion(CaptionMotion motion)
    {
        if (!CanApplyTitleMotion || graph is not { } view || titleMotion is not { } input) return;
        string value = ((int)motion).ToString(CultureInfo.InvariantCulture);
        if (input.Field.Value == value) return;
        ChangeVideoEffect(() => document.SetParameter(view, input.Node, input.Field, value));
    }

    /// <summary>Offer the available title motion presets.</summary>
    private Grid TitleMotionPicker(EffectGraph view, double width)
    {
        var field = titleMotion!.Value.Field;
        var picker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = Labels.Motions, Tag = TitleMotionInput,
            IsEnabled = CanApplyTitleMotion,
            SelectedIndex = int.TryParse(field.Value, CultureInfo.InvariantCulture, out int index) ? index : -1
        };
        string label = Labels.ParameterName("org.olivevideoeditor.Olive.text3", field.Id, Labels.CaptionEffects);
        AutomationProperties.SetName(picker, label);
        ToolTip.SetTip(picker, label);
        picker.SelectionChanged += (_, _) =>
        {
            if (graph != view || picker.SelectedIndex < 0) return;
            Try(() => ApplyTitleMotion((CaptionMotion)picker.SelectedIndex));
        };
        var caption = new TextBlock
        {
            Text = Labels.StyleFields[10], VerticalAlignment = VerticalAlignment.Center,
            Foreground = Panels.Text, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(picker, 1);
        return new Grid { Width = width, ColumnDefinitions = new("56,*"), Children = { caption, picker } };
    }
}
