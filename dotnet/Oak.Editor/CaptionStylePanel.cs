using System.Globalization;
using Avalonia;
using Oak.Application;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Open styling for the relevant cue or track.</summary>
    private Button StyleButton(Sequence sequence, Captions before, int track, Guid? cue)
    {
        var button = ActionButton(Labels.CaptionStyle, () =>
        {
            EnsureApplied();
            if (sequence.Id != selected?.Id) throw new InvalidOperationException(Labels.Select);
            var dialog = CaptionStyleDialog(before.Style(track, cue), sequence.Height, cue.HasValue, style =>
            {
                var next = before.SetStyle(track, cue, style);
                Change(() => document.ReplaceCaptions(sequence.Id, before, next));
            });
            _ = dialog.ShowDialog(this);
        });
        bool linked = !cue.HasValue && before.StyleLink(track) != null;
        button.IsEnabled = !before.Tracks[track].Locked && !linked;
        if (linked) ToolTip.SetTip(button, Labels.DetachStyle);
        return button;
    }

    /// <summary>Edit type and decoration settings in display units.</summary>
    private Window CaptionStyleDialog(CaptionStyle current, int height, bool local, Action<CaptionStyle?> commit)
    {
        var language = Labels.StyleFields;
        var culture = CultureInfo.InvariantCulture;
        var window = new Oak.Views.CaptionStyleView { DataContext = new Oak.Views.DialogHeading(Labels.CaptionStyle) };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        // Construct a labelled style field from its current value.
        TextBox Box(string value, string id) => new() { Text = value, Tag = id, Width = 182 };
        const double strokeEmRatio = 1;
        const double glowEmRatio = 1;
        var families = CaptionTypography.Families(FontManager.Current.SystemFonts.Select(f => f.Name), current.Font);
        var defaultName = Labels.Translate("captions.fontDefault", Local("默认字体", "Default font"));
        var missing = Labels.Translate("captions.fontMissing", Local("未安装", "Not installed"));
        var font = new ComboBox
        {
            Tag = "font", Width = 182,
            ItemsSource = families.Select(f => f.Name.Length == 0 ? defaultName :
                f.Missing ? $"{f.Name} ({missing})" : f.Name).ToArray(),
            SelectedIndex = Array.FindIndex(families, f => f.Name == current.Font)
        };
        var fontLabel = Labels.Translate("captions.font", language[0]);
        var sizeLabel = Labels.Translate("captions.fontPoints", Local("字号（pt）", "Size (pt)"));
        var sizeCulture = CultureInfo.CurrentCulture;
        var size = Box(CaptionTypography.Points(current.Size, height, sizeCulture), "size");
        Avalonia.Automation.AutomationProperties.SetName(font, fontLabel);
        Avalonia.Automation.AutomationProperties.SetName(size, sizeLabel);
        // Convert displayed point size to the stored relative size.
        double ReadSize()
        {
            if (CaptionTypography.TryFraction(size.Text, current.Size, height, sizeCulture, out double fraction))
                return fraction;
            size.Focus();
            throw new ArgumentException(Labels.Translate("captions.fontPointsInvalid",
                Local("字号须大于零且不能超过画面高度", "Size must be positive and fit the frame height")));
        }
        var weight = Box(current.Weight.ToString(culture), "weight");
        var italic = new CheckBox { Content = language[3], IsChecked = current.Italic };
        var underline = new CheckBox { Content = language[4], IsChecked = current.Underline };
        ParameterColorPicker ColorField(string hex,string tag)
        {
            InspectorColorMath.TryParseHex("#"+hex.TrimStart('#'),out var initial);
            var picker = new ParameterColorPicker(initial) { Tag=tag, EyedropperEnabled=true };
            picker.EyedropperRequested += () =>
            {
                RgbaColor sampled = default;
                BeginEyedropper(() =>
                {
                    if (!window.IsVisible) return false;
                    window.Hide();
                    return true;
                }, c => sampled=c, apply =>
                {
                    if (apply) picker.Value = EyedropperColorMath.ToSrgb(sampled);
                    if (!windowClosed && IsVisible) _ = window.ShowDialog(this);
                });
            };
            return picker;
        }
        static string Hex(ParameterColorPicker picker) => InspectorColorMath.FormatHex(picker.Value,true)[1..];
        var color = ColorField(current.Color, "rgba");
        var background = ColorField(current.Background, "background");
        var strokeLabel = Labels.Translate("captions.strokePixels", Local("描边（px）", "Stroke (px)"));
        var glowLabel = Labels.Translate("captions.glowPixels", Local("发光（px）", "Glow (px)"));
        var stroke = Box(CaptionTypography.EffectPixels(current.Size, current.Stroke, height,
            strokeEmRatio, sizeCulture), "stroke");
        var strokeColor = ColorField(current.StrokeColor, "stroke_color");
        var glow = Box(CaptionTypography.EffectPixels(current.Size, current.Glow, height,
            glowEmRatio, sizeCulture), "glow");
        Avalonia.Automation.AutomationProperties.SetName(stroke, strokeLabel);
        Avalonia.Automation.AutomationProperties.SetName(glow, glowLabel);
        // Convert a pixel decoration width to the style’s native units.
        double ReadEffect(TextBox value, double original, double emRatio, double fontSize)
        {
            if (CaptionTypography.TryEffect(value.Text, original, fontSize, height, emRatio,
                    sizeCulture, out double fraction)) return fraction;
            value.Focus();
            throw new ArgumentException(Labels.Translate("captions.effectPixelsInvalid",
                Local("描边和发光须为非负像素值，且项目比例不能超过 2",
                    "Stroke and glow need non-negative pixels within the project ratio limit of 2")));
        }
        var bypass = new CheckBox { Content = Labels.Bypass, IsChecked = current.Bypass };
        var motion = new ComboBox { ItemsSource = Labels.Motions, SelectedIndex = (int)current.Motion, Width = 182 };
        var unit = new ComboBox { ItemsSource = Labels.Units, SelectedIndex = (int)current.Unit, Width = 182 };
        var duration = Box(current.Duration.ToString(culture), "duration");
        var reverse = new CheckBox { Content = language[13], IsChecked = current.Reverse };
        // Validate all style fields together before applying them.
        Button Submit(string title, Func<CaptionStyle?> read)
        {
            var button = new Button { Content = title };
            button.Click += (_, _) =>
            {
                try { commit(read()); window.Close(); }
                catch (Exception e) { error.Text = e.Message; }
            };
            return button;
        }
        var apply = Submit(Labels.Apply, () =>
        {
            double fontSize = ReadSize();
            return current with
            {
                Font = font.SelectedIndex < 0 ? current.Font : families[font.SelectedIndex].Name, Size = fontSize,
                Weight = int.Parse(weight.Text ?? "", culture), Italic = italic.IsChecked == true,
                Underline = underline.IsChecked == true, Color = Hex(color), Background = Hex(background),
                Stroke = ReadEffect(stroke, current.Stroke, strokeEmRatio, fontSize),
                StrokeColor = Hex(strokeColor),
                Glow = ReadEffect(glow, current.Glow, glowEmRatio, fontSize), Bypass = bypass.IsChecked == true,
                Motion = (CaptionMotion)motion.SelectedIndex, Unit = (CaptionUnit)unit.SelectedIndex,
                Duration = long.Parse(duration.Text ?? "", culture), Reverse = reverse.IsChecked == true
            };
        });
        var cancel = new Button { Content = Labels.Discard };
        cancel.Click += (_, _) => window.Close();
        var actions = Row(apply, cancel);
        if (local) actions.Children.Add(Submit(Labels.Inherit, () => null));
        window.Fields.Children.Insert(0, Row(Field(fontLabel, font), Field(sizeLabel, size)));
        window.Fields.Children.Insert(1, Row(Field(language[2], weight), italic, underline));
        window.Fields.Children.Insert(2, Row(Field(language[5], color), Field(language[6], background)));
        window.Fields.Children.Insert(3, Row(Field(strokeLabel, stroke), Field(language[8], strokeColor)));
        window.Fields.Children.Insert(4, Row(Field(glowLabel, glow), bypass));
        window.Fields.Children.Insert(5, Row(Field(language[10], motion), Field(language[11], unit)));
        window.Fields.Children.Insert(6, Row(Field(language[12], duration), reverse));
        window.Fields.Children.Insert(7, error);
        window.Fields.Children.Insert(8, actions);
        return window;
    }
}
