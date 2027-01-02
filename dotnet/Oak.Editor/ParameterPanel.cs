using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static readonly string[] ThreeWayColorIds =
        ["shadows_color_in", "midtones_color_in", "highlights_color_in"];
    private readonly Dictionary<ulong, Control> parameterTargets = [];

    /// <summary>Recognize fields whose values are measured in image pixels.</summary>
    private readonly Oak.Views.ParameterTemplates parameterTemplates = new();
    private Grid ParameterRow(string key,string template)
    {
        var model=new Oak.Views.ParameterModel(key);
        var grid=(Grid)((Avalonia.Controls.Templates.IDataTemplate)parameterTemplates[template]!).Build(model)!;
        grid.DataContext=model;
        return grid;
    }
    private static bool IsPixelParameter(string nodeType, string fieldId) =>
        nodeType == "org.olivevideoeditor.Olive.text3" &&
        fieldId is "outline_width_in" or "glow_radius_in" or "size_in" or "pos_in" or "position_in" ||
        nodeType == "org.olivevideoeditor.Olive.blur" && fieldId == "radius_in";

    /// <summary>Reveal the inspector at the requested parameter group.</summary>
    private void JumpToParameters(ulong node)
    {
        if (!parameterTargets.TryGetValue(node, out var target)) return;
        right.Select(0);
        if (expandEffect.TryGetValue(node, out var expand)) expand();
        Dispatcher.UIThread.Post(() =>
        {
            if (!target.IsEffectivelyVisible) return;
            target.BringIntoView();
            target.Focus();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Choose editors from parameter metadata and component semantics.</summary>
    private void AddParameters(EffectGraph view, GraphNode node, StackPanel? group = null)
    {
        group ??= effectStack;
        if (node.Type == EditorSession.CompositionType) return;
        var fields = document.InspectorParameters(view, node.Id)
            .Where(field => node.Type != BuiltIn + "mask" || field.Id != "points_in" || field.Element >= 0)
            .Where(field => field.Id != "plain_text_in" || node.Type != "org.olivevideoeditor.Olive.text3")
            .ToArray();
        if (node.Type == "org.olivevideoeditor.Olive.text3" && view.Chain.Contains(node.Id))
        {
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].Id == "halign_in")
                    fields[i] = fields[i] with { Options = [Labels.Translate("ui.ParameterPanel.left", "Left"), Labels.Translate("ui.ParameterPanel.center", "Center"), Labels.Translate("ui.ParameterPanel.right", "Right")] };
                if (fields[i].Id == "valign_in")
                    fields[i] = fields[i] with { Options = [Labels.Translate("ui.ParameterPanel.top", "Top"), Labels.Translate("ui.ParameterPanel.middle", "Middle"), Labels.Translate("ui.ParameterPanel.bottom", "Bottom")] };
                if (fields[i].Id == "size_in" && fields.Any(f => f.Id == "auto_size_in" && f.Value == "1"))
                {
                    var size = document.TitleExtent(node.Id, new Rational(0, 1));
                    fields[i] = fields[i] with { Value = FormattableString.Invariant($"{size.Width} {size.Height}") };
                }
            }
            int index = Array.FindIndex(fields, f => f.Id == TitleMotionInput && f.Kind == ParameterKind.Combo);
            if (index >= 0)
            {
                fields[index] = fields[index] with { Options = Labels.Motions };
                titleMotion = (node.Id, fields[index]);
            }
        }
        RampStops? rampStops=null;
        if (node.Type == "org.olivevideoeditor.Olive.ramp" && fields.FirstOrDefault(f => f.Id == "ramp_mode_in") is {} mode)
        {
            if (fields.Any(f=>f.Id==RampStops.Position(0)))
            {
                var slots=fields.Where(f=>f.Element<0).ToDictionary(f=>f.Id);
                RgbaColor Read(string key)=>ColorValue(slots[key].Value,new(1,1,1,1));
                List<RampStops.Stop> stops=[new(-1,0,Read("color0_in")),new(-2,1,Read("color1_in"))];
                for (int i=0;i<RampStops.Count;i++)
                    if (double.TryParse(slots[RampStops.Position(i)].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double at) && at>0 && at<1)
                        stops.Add(new(i,at,Read(RampStops.ColorKey(i))));
                void Save(int slot,double at,RgbaColor? color)
                {
                    Try(()=>Change(()=>{
                        if (color is {} c)
                            document.SetParameter(view,node.Id,slots[RampStops.ColorKey(slot)],InspectorColorMath.FormatColor(c));
                        string pos=RampStops.Position(slot);
                        if (at<0 || slots[pos].Value!=at.ToString("R",CultureInfo.InvariantCulture))
                            document.SetParameter(color.HasValue ? document.Graph(view.Sequence,view.Clip) : view,node.Id,slots[pos],at.ToString("R",CultureInfo.InvariantCulture));
                    },scope:RefreshScope.VideoEffect));
                }
                rampStops=new RampStops(stops,int.Parse(mode.Value,CultureInfo.InvariantCulture),Save,
                    (picker,apply)=>Try(()=>{
                        var before=picker.Value;
                        BeginEyedropper(()=>picker.IsEffectivelyEnabled,c=>picker.Value=c,
                            ok=>{ if (ok) apply(picker.Value); else picker.Value=before; });
                    })) { IsEnabled=!view.Locked };
                group.Children.Add(rampStops);
                fields=fields.Where(f=>!RampStops.IsSlot(f.Id)).ToArray();
            }
            fields = fields.Where(f => mode.Value != "2" || f.Id != "color1_in")
                .Select(f => f.Id == mode.Id ? f with { Options = Labels.RampOptions } :
                    f.Id=="ramp_curve_in" ? f with { Options=Labels.RampCurves } : f).ToArray();
        }
        var bands = ThreeWayColorIds.Select(id =>
            fields.FirstOrDefault(field => field.Id == id && field.Kind == ParameterKind.Color)).ToArray();
        string[] wheelIds = bands.All(field => field != null) ? ThreeWayColorIds : [];

        bool matrix = node.Type is "org.olivevideoeditor.Olive.transform" or "org.olivevideoeditor.Olive.ortho";
        CheckBox? uniformScale = null;
        Action? updateScale = null;
        StackPanel? linkedScaleColumn = null;
        foreach (var field in fields)
        {
            string translated = Labels.ParameterName(node.Type, field.Id, field.Label);
            if (node.Type == "org.olivevideoeditor.Olive.ramp" && fields.Any(f => f.Id == "ramp_mode_in" && f.Value is "1" or "2"))
                translated = Labels.RadialLabel(field.Id,translated);
            if (IsPixelParameter(node.Type, field.Id)) translated += " (px)";
            string label = field.Element < 0 ? translated : $"{translated} [{field.Element}]";
            if (field.Kind == ParameterKind.Button)
            {
                var button = ActionButton(string.IsNullOrWhiteSpace(label) ? field.Id : label,
                    () => Change(() => document.PushParameterButton(view, node.Id, field.Id),
                        scope: RefreshScope.VideoEffect), field.Id);
                parameterTargets.TryAdd(node.Id, button);
                group.Children.Add(button);
                continue;
            }
            bool numeric = field.Kind is ParameterKind.Integer or ParameterKind.Float;
            int componentCount = field.Kind switch
            {
                ParameterKind.Vector2 => 2,
                ParameterKind.Vector3 => 3,
                ParameterKind.Vector4 => 4,
                _ => 0
            };
            string[]? components = componentCount > 0 ? SplitComponents(field.Value, componentCount) : null;
            var componentBoxes = new List<TextBox>();
            var componentSliders = new List<Slider>();
            bool ocioComponents = components is { Length: 4 } &&
                node.Type.StartsWith("org.olivevideoeditor.Olive.", StringComparison.Ordinal) &&
                (field.Id.StartsWith("ocio_grading_primary_", StringComparison.Ordinal) ||
                 field.Id.StartsWith("OCIO_NAMESPACE_grading_primary_", StringComparison.Ordinal));
            bool scaleComponents = matrix && field.Id == "scale_in" && components is { Length: 2 };
            bool fineRotation = matrix && field.Id == "rot_in" && field.Kind == ParameterKind.Float;
            TextBox? box = null;
            Slider? slider = null;
            CheckBox? check = null;
            ComboBox? choice = null;
            ParameterColorPicker? picker = null;
            ColorWheelControl? wheel = null;
            Control editor;
            Control focusTarget;
            string hint = label;

            if (numeric)
            {
                bool integer = field.Kind == ParameterKind.Integer;
                double value = Number(field.Value, 0);
                double? minimum = field.Minimum is { Count: > 0 } min ? min[0] : null;
                double? maximum = field.Maximum is { Count: > 0 } max ? max[0] : null;
                NumericSliderRange? range = fineRotation
                    ? value < -15 || value > 15
                        ? new NumericSliderRange(value - 15, value + 15, .1)
                        : new NumericSliderRange(-15, 15, .1)
                    : InspectorNumericMath.SliderRange(field.Id, value, minimum, maximum, integer, node.Type);
                box = new TextBox
                {
                    Text = fineRotation ? field.Value : PassiveNumber(field.Value), Width = 88, MinHeight = 32,
                    HorizontalAlignment = HorizontalAlignment.Left, TextAlignment = TextAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center, Tag = field.Id, IsEnabled = !view.Locked
                };
                if (range is { } sliderRange)
                {
                    var numericRow = ParameterRow(field.Id,"Scalar");
                    slider = (Slider)numericRow.Children[0];
                    slider.Minimum = sliderRange.Minimum;
                    slider.Maximum = sliderRange.Maximum;
                    slider.Value = Math.Clamp(value,sliderRange.Minimum,sliderRange.Maximum);
                    slider.SmallChange = slider.TickFrequency = sliderRange.Step;
                    slider.LargeChange = sliderRange.Step * 10;
                    slider.IsSnapToTickEnabled = integer || fineRotation;
                    slider.IsEnabled = !view.Locked;
                    hint = $"{label} [{CompactNumber(sliderRange.Minimum)}, {CompactNumber(sliderRange.Maximum)}]";
                    Grid.SetColumn(box, 1);
                    numericRow.Children.Add(box);
                    editor = numericRow;
                }
                else editor = box;
                focusTarget = box;
            }
            else if (components != null)
            {
                string[] names = InspectorNumericMath.ComponentLabels(field.Id, componentCount, Labels.Chinese, Labels.Packs);
                if (scaleComponents)
                {
                    var vectorEditor = new WrapPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left
                    };
                    for (int i = 0; i < componentCount; i++)
                    {
                        string componentName = names[i];
                        double number = Number(components[i], 0);
                        var range = ComponentSliderRange(node.Type, field, i, number);
                        string componentHint = $"{label} · {componentName}";
                        var componentSlider = new Slider
                        {
                            Minimum = range.Minimum, Maximum = range.Maximum,
                            Value = Math.Clamp(number, range.Minimum, range.Maximum),
                            SmallChange = range.Step, LargeChange = range.Step * 10,
                            TickFrequency = range.Step, IsSnapToTickEnabled = true,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Center,
                            MinWidth = 0, MinHeight = 28, IsEnabled = !view.Locked,
                            Tag = $"{field.Id}:{i}"
                        };
                        var componentBox = new TextBox
                        {
                            Text = components[i], Width = 72, MinWidth = 0, MinHeight = 28,
                            Padding = new Thickness(4, 2), TextAlignment = TextAlignment.Left,
                            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                            Tag = $"{field.Id}:{i}", IsEnabled = !view.Locked
                        };
                        AutomationProperties.SetName(componentSlider, componentHint);
                        ToolTip.SetTip(componentSlider,
                            $"{componentHint} [{CompactNumber(range.Minimum)}, {CompactNumber(range.Maximum)}]");
                        AutomationProperties.SetName(componentBox, componentHint);
                        ToolTip.SetTip(componentBox, componentHint);
                        componentSliders.Add(componentSlider);
                        componentBoxes.Add(componentBox);
                        var componentRow = ParameterRow(field.Id,"Component");
                        Grid.SetColumn(componentBox, 1);
                        componentRow.Children.Add(componentSlider);
                        componentRow.Children.Add(componentBox);
                        vectorEditor.Children.Add(new StackPanel
                        {
                            Width = 240, Spacing = 2, Margin = new Thickness(0, 0, 6, 6),
                            Children =
                            {
                                new TextBlock { Text = componentName, TextWrapping = TextWrapping.Wrap },
                                componentRow
                            }
                        });
                    }
                    editor = vectorEditor;
                    focusTarget = componentBoxes[0];
                }
                else if (ocioComponents)
                {
                    var vectorEditor = new Grid
                    {
                        ColumnDefinitions = new("Auto,*,Auto"),
                        RowDefinitions = new("Auto,Auto,Auto,Auto"),
                        ColumnSpacing = 6, RowSpacing = 4, MinWidth = 0,
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    var policy = ParameterLimits.For(node.Type, field.Id);
                    for (int i = 0; i < componentCount; i++)
                    {
                        string componentName = names[i];
                        double number = Number(components[i], 0);
                        var range = ComponentSliderRange(node.Type, field, i, number);
                        double? manualLow = BoundAt(field.Minimum, i) ?? policy?.Minimum;
                        double? manualHigh = BoundAt(field.Maximum, i) ?? policy?.Maximum;
                        string componentHint = $"{label} · {componentName}";
                        var componentSlider = new Slider
                        {
                            Minimum = range.Minimum, Maximum = range.Maximum,
                            Value = Math.Clamp(number, range.Minimum, range.Maximum),
                            SmallChange = range.Step, LargeChange = range.Step * 10,
                            TickFrequency = range.Step,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Center,
                            MinWidth = 0, MinHeight = 28, IsEnabled = !view.Locked,
                            Tag = $"{field.Id}:{i}"
                        };
                        var componentBox = new TextBox
                        {
                            Text = PassiveNumber(components[i]), Width = 68, MinWidth = 0, MinHeight = 28,
                            Padding = new Thickness(4, 2), TextAlignment = TextAlignment.Left,
                            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                            Tag = $"{field.Id}:{i}", IsEnabled = !view.Locked
                        };
                        AutomationProperties.SetName(componentSlider, componentHint);
                        ToolTip.SetTip(componentSlider,
                            $"{componentHint} [{CompactNumber(range.Minimum)}, {CompactNumber(range.Maximum)}]");
                        AutomationProperties.SetName(componentBox, componentHint);
                        ToolTip.SetTip(componentBox, manualLow is { } lo && manualHigh is { } hi ?
                            $"{componentHint} [{CompactNumber(lo)}, {CompactNumber(hi)}]" : componentHint);
                        componentSliders.Add(componentSlider);
                        componentBoxes.Add(componentBox);
                        var componentLabel = new TextBlock
                        {
                            Text = componentName, TextWrapping = TextWrapping.NoWrap,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetRow(componentLabel, i);
                        Grid.SetRow(componentSlider, i);
                        Grid.SetRow(componentBox, i);
                        Grid.SetColumn(componentSlider, 1);
                        Grid.SetColumn(componentBox, 2);
                        vectorEditor.Children.Add(componentLabel);
                        vectorEditor.Children.Add(componentSlider);
                        vectorEditor.Children.Add(componentBox);
                    }
                    editor = vectorEditor;
                    focusTarget = componentBoxes[0];
                }
                else
                {
                    var vectorEditor = new WrapPanel
                    {
                        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left
                    };
                    for (int i = 0; i < componentCount; i++)
                    {
                        string componentName = names[i];
                        var componentBox = new TextBox
                        {
                            Text = components[i], Width = 72, MinWidth = 0, Tag = $"{field.Id}:{i}",
                            HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = !view.Locked
                        };
                        AutomationProperties.SetName(componentBox, $"{label} · {componentName}");
                        ToolTip.SetTip(componentBox, $"{label} · {componentName}");
                        componentBoxes.Add(componentBox);
                        vectorEditor.Children.Add(new StackPanel
                        {
                            Width = 76, Spacing = 2, Margin = new Thickness(0, 0, 6, 6),
                            Children =
                            {
                                new TextBlock { Text = componentName, TextWrapping = TextWrapping.Wrap },
                                componentBox
                            }
                        });
                    }
                    editor = vectorEditor;
                    focusTarget = componentBoxes[0];
                }
            }
            else if (field.Kind == ParameterKind.Boolean)
            {
                check = new CheckBox
                {
                    IsChecked = field.Value == "1", IsEnabled = !view.Locked,
                    HorizontalAlignment = HorizontalAlignment.Left, Tag = field.Id
                };
                editor = check;
                focusTarget = check;
            }
            else if (field.Kind == ParameterKind.Combo && field.Options.Count != 0)
            {
                choice = new ComboBox
                {
                    ItemsSource = field.Options, MinWidth = 0, IsEnabled = !view.Locked,
                    HorizontalAlignment = HorizontalAlignment.Stretch, Tag = field.Id
                };
                if (int.TryParse(field.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
                    index >= 0 && index < field.Options.Count) choice.SelectedIndex = index;
                editor = choice;
                focusTarget = choice;
            }
            else if (field.Kind == ParameterKind.Color && wheelIds.Contains(field.Id))
            {
                wheel = new ColorWheelControl(ColorValue(field.Value, new(.5, .5, .5, 1)))
                {
                    IsEnabled = !view.Locked, HorizontalAlignment = HorizontalAlignment.Left, Tag = field.Id
                };
                hint = $"{label} · {Labels.Translate("avalonia.DoubleClickToReset",
                    Labels.Chinese ? "双击重置" : "Double-click to reset")}";
                picker = new ParameterColorPicker(wheel.Value) { IsEnabled = !view.Locked };
                editor = new StackPanel { Spacing=4, Children = { wheel, picker } };
                focusTarget = wheel;
            }
            else if (field.Kind == ParameterKind.Color)
            {
                picker = new ParameterColorPicker(ColorValue(field.Value, new(0, 0, 0, 1)))
                {
                    IsEnabled = !view.Locked, HorizontalAlignment = HorizontalAlignment.Left, Tag = field.Id
                };
                editor = picker;
                focusTarget = picker.SwatchButton;
            }
            else
            {
                box = new TextBox
                {
                    Text = field.Value, MinWidth = 0, Tag = field.Id, IsEnabled = !view.Locked,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                editor = box;
                focusTarget = box;
            }

            string current = field.Value;
            string committed = field.Value;
            bool syncing = false, gesturing = false, writing = false;
            // Read the field value for this editor.
            string Value() => current;

            // Synchronize visual controls without feeding changes back.
            void SyncVisual(string text)
            {
                if (check != null) check.IsChecked = text == "1";
                if (choice != null && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out int selected) && selected >= 0 && selected < field.Options.Count)
                    choice.SelectedIndex = selected;
                if (slider != null && TryNumber(text, out double number))
                {
                    if (fineRotation && (number < slider.Minimum || number > slider.Maximum))
                    {
                        double minimum = number - 15, maximum = number + 15;
                        if (minimum > slider.Maximum) slider.Maximum = maximum;
                        slider.Minimum = minimum;
                        slider.Maximum = maximum;
                        hint = $"{label} [{CompactNumber(minimum)}, {CompactNumber(maximum)}]";
                        ToolTip.SetTip(slider, hint);
                    }
                    slider.Value = Math.Clamp(number, slider.Minimum, slider.Maximum);
                }
                if (componentSliders.Count > 0)
                {
                    string[] values = SplitComponents(text, componentSliders.Count);
                    for (int i = 0; i < componentSliders.Count; i++)
                    {
                        string value = scaleComponents && i == 1 && uniformScale?.IsChecked == true ? values[0] : values[i];
                        if (TryNumber(value, out double componentNumber))
                            componentSliders[i].Value = Math.Clamp(componentNumber,
                                componentSliders[i].Minimum, componentSliders[i].Maximum);
                    }
                }
                if (picker != null && InspectorColorMath.TryParseColor(text, out var picked))
                    picker.Value = picked;
                if (wheel != null && InspectorColorMath.TryParseColor(text, out var turned))
                    wheel.Value = InspectorColorMath.Clamp(turned);
            }

            // Update displayed text under the synchronization guard.
            void SetText(string text)
            {
                current = text;
                syncing = true;
                try
                {
                    if (box != null) box.Text = numeric && !box.IsFocused && !fineRotation ? PassiveNumber(text) : text;
                    if (components != null)
                    {
                        string[] values = SplitComponents(text, components.Length);
                        Array.Copy(values, components, components.Length);
                        for (int i = 0; i < componentBoxes.Count; i++)
                            componentBoxes[i].Text = ocioComponents && !componentBoxes[i].IsFocused ?
                                PassiveNumber(components[i]) : components[i];
                        if (matrix && field.Id == "scale_in") updateScale?.Invoke();
                    }
                    SyncVisual(text);
                }
                finally { syncing = false; }
            }

            // A footage parameter may change the actual media binding.
            var refresh = node.Role == GraphRole.Effect ? RefreshScope.VideoEffect : RefreshScope.Project;
            // Route field edits through the active effect session.
            void EditParameter(Action edit) => Change(edit, scope: refresh);

            // Submit the current editor value.
            bool Commit(bool allowKeyframes = false)
            {
                string text = Value();
                if (syncing || writing) return false;
                if (view.Locked || text == committed || field.Keys.Count != 0 && !allowKeyframes) return true;
                bool saved = false;
                writing = true;
                try
                {
                    Try(() => EditParameter(() =>
                    {
                        Rational? time = null;
                        var mode = CurveMode.Linear;
                        if (field.Keys.Count != 0)
                        {
                            if (selected is not { } sequence || sequence.Id != view.Sequence)
                                throw new InvalidOperationException(Labels.Translate("avalonia.KeyOutsideClip",
                                    Local("请将播放头移到选中的未锁定片段内。", "Move the playhead inside the selected unlocked clip.")));
                            time = document.KeyframeTime(view.Sequence, view.Clip,
                                SequenceTime(sequence, sequenceViewer.Position), true);
                            mode = field.Keys.FirstOrDefault(key =>
                                (Int128)key.Time.Numerator * time.Value.Denominator ==
                                (Int128)time.Value.Numerator * key.Time.Denominator)?.Mode ?? CurveMode.Linear;
                        }
                        try { document.SetParameter(view, node.Id, field, text, time, mode); }
                        catch (ArgumentOutOfRangeException) when (field.Minimum is { Count: 1 } lo && field.Maximum is { Count: 1 } hi)
                        {
                            SetText(committed);
                            throw new InvalidOperationException(Labels.Format("ui.ParameterPanel.0_must_be_between_1_and", "{0} must be between {1} and {2}.", label, lo[0], hi[0]));
                        }
                        catch (ArgumentOutOfRangeException) when (ocioComponents)
                        {
                            SetText(committed);
                            var (low, high) = ManualRange(node.Type, field, componentCount);
                            throw new InvalidOperationException(double.IsFinite(low) && double.IsFinite(high) ?
                                Labels.Format("ui.ParameterPanel.0_must_be_between_1_and", "{0} must be between {1} and {2}.", label, CompactNumber(low), CompactNumber(high)) :
                                Labels.Format("ui.ParameterPanel.0_is_outside_the_allowed_range", "{0} is outside the allowed range.", label));
                        }
                        committed = text;
                        saved = true;
                    }));
                }
                finally { writing = false; }
                return saved;
            }

            ParameterPreview? previews = null;
            // Start a continuous change for one undo gesture.
            void BeginGesture()
            {
                if (syncing || gesturing || view.Locked || field.Keys.Count != 0) return;
                Try(() =>
                {
                    EnsureApplied();
                    ClearCache();
                    document.BeginParameterGesture(label);
                    previews = new(() => sequenceViewer.Pending, PreviewValue);
                    gesturing = true;
                });
            }

            // Handle changes from the active value control.
            void ValueChanged()
            {
                if (!gesturing) { Commit(); return; }
                previews!.Update(Value());
            }

            // Show an intermediate value while dragging.
            void PreviewValue(string value)
            {
                Try(() =>
                {
                    try
                    {
                        document.PreviewParameter(view, node.Id, field, value);
                        sequenceViewer.Redraw();
                    }
                    catch { EndGesture(false); throw; }
                });
            }

            // Finish the continuous edit.
            void EndGesture(bool commit)
            {
                if (!gesturing) return;
                gesturing = false;
                Try(() => Finish(commit));
            }

            // Finalize the pending parameter change.
            void Finish(bool commit)
            {
                var final = previews!.Close(commit);
                previews = null;
                try
                {
                    if (final != null) document.PreviewParameter(view, node.Id, field, final);
                    document.EndParameterGesture(commit);
                }
                catch
                {
                    SetText(committed);
                    if (commit) document.EndParameterGesture(false);
                    throw;
                }
                if (commit)
                {
                    committed = Value();
                    status.Text = Labels.Changed;
                    RefreshInspectorEdit(refresh);
                }
                else
                {
                    SetText(committed);
                    sequenceViewer.Redraw();
                }
            }

            // Apply a color selection to the bound field.
            void SetColor(RgbaColor color, bool allowKeyframes = false)
            {
                if (syncing || view.Locked) return;
                SetText(InspectorColorMath.FormatColor(color));
                if (allowKeyframes) Commit(true);
                else ValueChanged();
            }

            // Connect text entry and commit events.
            void WireTextEditor(TextBox edit, bool numericEdit, int component)
            {
                // Capture the exact edit synchronously. A deferred TextChanged would also
                // fire after formatting and replace the stored value with the rounded label.
                edit.TextChanging += (_, _) =>
                {
                    if (syncing) return;
                    if (component >= 0)
                    {
                        string edited = edit.Text ?? "";
                        components![component] = edited;
                        current = string.Join(" ", components);
                        if (component < componentSliders.Count && TryNumber(edited, out double typed))
                        {
                            var target = componentSliders[component];
                            double clamped = Math.Clamp(typed, target.Minimum, target.Maximum);
                            if (target.Value != clamped)
                            {
                                syncing = true;
                                try { target.Value = clamped; }
                                finally { syncing = false; }
                            }
                        }
                        if (component == 0 && matrix && field.Id == "scale_in") updateScale?.Invoke();
                        return;
                    }
                    current = edit.Text ?? "";
                    syncing = true;
                    try { SyncVisual(current); }
                    finally { syncing = false; }
                };
                edit.GotFocus += (_, _) =>
                {
                    if (syncing) return;
                    if (ocioComponents && component >= 0)
                    {
                        syncing = true;
                        try { edit.Text = components![component]; }
                        finally { syncing = false; }
                    }
                    else if (numericEdit && component < 0)
                    {
                        syncing = true;
                        try { edit.Text = current; }
                        finally { syncing = false; }
                    }
                };
                edit.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        Commit(true);
                        e.Handled = true;
                    }
                    else if (e.Key == Key.Escape)
                    {
                        SetText(committed);
                        e.Handled = true;
                    }
                };
                edit.LostFocus += (_, _) =>
                {
                    bool valid = Commit(true);
                    if (numericEdit) SetText(valid ? current : committed);
                };
            }

            if (box != null) WireTextEditor(box, numeric, -1);
            for (int i = 0; i < componentBoxes.Count; i++) WireTextEditor(componentBoxes[i], ocioComponents, i);

            if (matrix && field.Id == "scale_in" && components is { Length: 2 })
            {
                // Quercus uses X twice when linked. Mirror only the displayed Y,
                // preserving its independent value (including each key's Y) for unlink.
                updateScale = () =>
                {
                    bool linked = uniformScale?.IsChecked == true;
                    componentBoxes[1].IsEnabled = !view.Locked && !linked;
                    componentSliders[1].IsEnabled = !view.Locked && !linked;
                    bool wasSyncing = syncing;
                    syncing = true;
                    try
                    {
                        string displayed = components[linked ? 0 : 1];
                        componentBoxes[1].Text = displayed;
                        if (TryNumber(displayed, out double number))
                            componentSliders[1].Value = Math.Clamp(number,
                                componentSliders[1].Minimum, componentSliders[1].Maximum);
                    }
                    finally { syncing = wasSyncing; }
                };
            }

            if (check != null)
            {
                if (matrix && field.Id == "uniform_scale_in") uniformScale = check;
                check.IsCheckedChanged += (_, _) =>
                {
                    if (syncing || view.Locked) return;
                    SetText(check.IsChecked == true ? "1" : "0");
                    Commit(true);
                };
            }
            if (choice != null)
            {
                choice.SelectionChanged += (_, _) =>
                {
                    if (syncing || view.Locked || choice.SelectedIndex < 0) return;
                    SetText(choice.SelectedIndex.ToString(CultureInfo.InvariantCulture));
                    Commit(true);
                };
            }
            // Group slider movement into a single editing gesture.
            void WireSliderGesture(Slider target)
            {
                target.AddHandler(PointerWheelChangedEvent, (_, e) =>
                {
                    if (!target.IsKeyboardFocusWithin || gesturing || view.Locked || e.Delta.Y == 0) return;
                    double step = target.SmallChange;
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !target.IsSnapToTickEnabled) step *= .1;
                    target.Value = Math.Clamp(target.Value + Math.Sign(e.Delta.Y) * step, target.Minimum, target.Maximum);
                    e.Handled = true;
                }, RoutingStrategies.Tunnel);
                IPointer? pointer = null;
                target.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    if (!e.GetCurrentPoint(target).Properties.IsLeftButtonPressed || gesturing) return;
                    BeginGesture();
                    if (gesturing) pointer = e.Pointer;
                }, RoutingStrategies.Tunnel);
                target.AddHandler(PointerReleasedEvent, (_, e) =>
                {
                    if (e.Pointer != pointer) return;
                    pointer = null;
                    EndGesture(true);
                }, RoutingStrategies.Tunnel, true);
                target.AddHandler(PointerCaptureLostEvent, (_, e) =>
                {
                    if (e.Pointer != pointer) return;
                    pointer = null;
                    EndGesture(false);
                }, RoutingStrategies.Bubble, true);
            }

            if (slider != null)
            {
                slider.ValueChanged += (_, _) =>
                {
                    if (syncing || view.Locked) return;
                    SetText(field.Kind == ParameterKind.Integer ?
                        Math.Round(slider.Value).ToString(CultureInfo.InvariantCulture) : fineRotation ?
                        slider.Value.ToString("0.0", CultureInfo.InvariantCulture) :
                        slider.Value.ToString("R", CultureInfo.InvariantCulture));
                    ValueChanged();
                };
                WireSliderGesture(slider);
            }
            for (int i = 0; i < componentSliders.Count; i++)
            {
                int component = i;
                var target = componentSliders[component];
                target.ValueChanged += (_, _) =>
                {
                    if (syncing || view.Locked) return;
                    components![component] = target.Value.ToString("R", CultureInfo.InvariantCulture);
                    current = string.Join(" ", components);
                    syncing = true;
                    try
                    {
                        componentBoxes[component].Text = ocioComponents ?
                            PassiveNumber(components[component]) : components[component];
                        if (component == 0 && scaleComponents) updateScale?.Invoke();
                    }
                    finally { syncing = false; }
                    ValueChanged();
                };
                WireSliderGesture(target);
            }
            if (picker != null)
            {
                picker.ColorCommitted += color => SetColor(color, true);
                picker.EyedropperEnabled = !view.Locked && field.Keys.Count == 0;
                picker.EyedropperRequested += () => Try(() =>
                {
                    // Preview only the swatch. Re-rendering the effect while sampling
                    // would change the pixel under the pointer and pollute undo.
                    var before = picker.Value;
                    BeginEyedropper(() => picker.IsEffectivelyEnabled,
                        sampled => picker.Value = sampled,
                        commit =>
                        {
                            if (commit && picker.IsEffectivelyEnabled) SetColor(picker.Value);
                            else picker.Value = before;
                        });
                });
            }
            if (wheel != null)
            {
                wheel.GestureStarted += BeginGesture;
                wheel.ColorChanged += color => SetColor(color);
                wheel.GestureEnded += EndGesture;
            }

            // Vector inputs carry their own axis names, including the first focus target.
            if (components == null)
            {
                AutomationProperties.SetName(focusTarget, label);
                ToolTip.SetTip(focusTarget, hint);
            }
            if (slider != null)
            {
                AutomationProperties.SetName(slider, label);
                ToolTip.SetTip(slider, hint);
            }
            if (picker != null)
            {
                string pickerName = Labels.Translate("parameter.color_picker",
                    Labels.Chinese ? $"{label} 颜色选择器" : $"{label} color picker").Replace("{label}", label);
                AutomationProperties.SetName(picker.SwatchButton, pickerName);
            }
            parameterTargets.TryAdd(node.Id, focusTarget);

            if (matrix && field.Id == "uniform_scale_in" && check != null && linkedScaleColumn != null)
            {
                // The scale and link inputs share a column but keep distinct animation tracks.
                check.Content = Labels.Translate("avalonia.LinkScaleAxes", Local("链接 X 和 Y", "Link X and Y"));
                AutomationProperties.SetName(check, (string)check.Content);
                linkedScaleColumn.Children.Insert(1, check);
                if (!field.Animatable) continue;
                AddKeys(new(view.Clip, node.Id, $"{field.Id}:{field.Element}",
                        $"{Labels.EffectName(node.Type, node.Label)} · {label}", check, true), field.Keys, view.Locked, Labels.MediaTime, key => SetText(key.Value),
                    (time, mode) => EditParameter(() => document.SetParameter(view, node.Id, field, Value(), time, mode)),
                    time => EditParameter(() => document.RemoveKey(view, node.Id, field, time)), linkedScaleColumn, collapseEmpty: true);
                continue;
            }
            var row = ParameterRow(label, "Property");
            if ((numeric || components != null) && !view.Locked && row.Children[0] is TextBlock caption)
            {
                ToolTip.SetTip(caption, label + Local(" · 双击恢复默认值", " · Double-click to reset"));
                caption.DoubleTapped += (_, e) =>
                {
                    e.Handled = true;
                    Try(() =>
                    {
                        var original = EditorSession.BuiltinParameters(node.Type)
                            .FirstOrDefault(p => p.Id == field.Id && p.Element == field.Element);
                        if (original == null)
                        {
                            ReportActivity(Local("此参数没有可用的默认值", "No default available for this parameter"), Notice.Warning);
                            return;
                        }
                        SetText(original.Value);
                        Commit(true);
                    });
                };
                if (numeric && slider != null)
                {
                    caption.Cursor = new Cursor(StandardCursorType.SizeWestEast);
                    IPointer? scrub = null;
                    double origin = 0, initial = 0;
                    caption.PointerPressed += (_, e) =>
                    {
                        if (e.ClickCount != 1 || !e.GetCurrentPoint(caption).Properties.IsLeftButtonPressed ||
                            !TryNumber(Value(),out initial)) return;
                        origin = e.GetPosition(this).X;
                        scrub = e.Pointer;
                        scrub.Capture(caption);
                    };
                    caption.PointerMoved += (_, e) =>
                    {
                        if (e.Pointer != scrub) return;
                        double delta = e.GetPosition(this).X - origin;
                        if (!gesturing && Math.Abs(delta) < 3) return;
                        if (!gesturing && field.Keys.Count == 0) BeginGesture();
                        double step = slider.SmallChange;
                        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) step *= .1;
                        double value = Math.Clamp(initial + step * delta, slider.Minimum, slider.Maximum);
                        if (field.Kind == ParameterKind.Integer) value = Math.Round(value);
                        SetText(value.ToString("R", CultureInfo.InvariantCulture));
                        if (gesturing) ValueChanged();
                    };
                    caption.PointerReleased += (_, e) =>
                    {
                        if (scrub != e.Pointer) return;
                        scrub = null;
                        e.Pointer.Capture(null);
                        if (gesturing) EndGesture(true);
                        else if (Value() != committed) Commit(true);
                    };
                    caption.PointerCaptureLost += (_, _) =>
                    {
                        if (scrub == null) return;
                        scrub = null;
                        if (gesturing) EndGesture(false);
                        else SetText(committed);
                    };
                }
            }
            var editorColumn = row.Children.OfType<StackPanel>().Single();
            editorColumn.Children.Add(editor);
            if (components is { Length: 2 } && HasPositionAxes(node.Type, field.Id))
            {
                editorColumn.Children.Add(PositionControls(field.Id, label, view.Locked, axis =>
                {
                    // Preserve the other component verbatim, including its precision.
                    if (selected is not { } sequence) return;
                    var target = EffectHandles.CenterOffset(field.Id, sequence.Width, sequence.Height);
                    SetText(FormattableString.Invariant(axis == 0
                        ? (FormattableString)$"{target.X} {components[1]}" : $"{components[0]} {target.Y}"));
                    ValueChanged();
                }, unit =>
                {
                    if (selected is not { } seq || !editorColumn.IsEffectivelyVisible || graph != view) return;
                    var center = EffectHandles.CenterOffset(field.Id,seq.Width,seq.Height);
                    SetText(FormattableString.Invariant($"{(unit.X-.5)*seq.Width+center.X:0.####} {(unit.Y-.5)*seq.Height+center.Y:0.####}"));
                    ValueChanged();
                }));
            }
            if (matrix && field.Id == "scale_in" && components is { Length: 2 }) linkedScaleColumn = editorColumn;
            group.Children.Add(row);

            if (!field.Animatable) continue;
            AddKeys(new(view.Clip, node.Id, $"{field.Id}:{field.Element}",
                    $"{Labels.EffectName(node.Type, node.Label)} · {label}", row, true), field.Keys, view.Locked, Labels.MediaTime, key => SetText(key.Value),
                (time, mode) => EditParameter(() => document.SetParameter(view, node.Id, field, Value(), time, mode)),
                time => EditParameter(() => document.RemoveKey(view, node.Id, field, time)), editorColumn, collapseEmpty: true);
        }
        if (uniformScale != null && updateScale != null)
        {
            updateScale();
            uniformScale.IsCheckedChanged += (_, _) => updateScale();
        }
    }

    /// <summary>Derive a useful drag interval for one component.</summary>
    private static NumericSliderRange ComponentSliderRange(string nodeType, EffectParameter field, int index, double value)
    {
        double? boundLow = BoundAt(field.Minimum, index);
        double? boundHigh = BoundAt(field.Maximum, index);
        double? minimum = boundLow, maximum = boundHigh;
        if (ParameterLimits.For(nodeType, field.Id) is { } policy)
        {
            minimum = Math.Max(minimum ?? policy.Minimum, policy.Low);
            maximum = Math.Min(maximum ?? policy.Maximum, policy.High);
        }
        if (minimum is double low && maximum is double high && double.IsFinite(low) && double.IsFinite(high) &&
            low < high && high - low <= 16384 && double.IsFinite(value))
        {
            // Keep an HDR value reachable on the slider instead of pinning its thumb
            // to a soft bound where a press would overwrite it.
            if (value < low || value > high)
                return InspectorNumericMath.Range(value, Math.Min(low, value), Math.Max(high, value), false);
            return InspectorNumericMath.Range(value, low, high, false);
        }
        return InspectorNumericMath.Range(double.IsFinite(value) ? value : 0, boundLow, boundHigh, false);
    }

    /// <summary>Determine the allowed range for typed values.</summary>
    private static (double Low, double High) ManualRange(string nodeType, EffectParameter field, int count)
    {
        var policy = ParameterLimits.For(nodeType, field.Id);
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            low = Math.Min(low, BoundAt(field.Minimum, i) ?? policy?.Minimum ?? double.NegativeInfinity);
            high = Math.Max(high, BoundAt(field.Maximum, i) ?? policy?.Maximum ?? double.PositiveInfinity);
        }
        return (low, high);
    }

    /// <summary>Read a component limit with scalar fallback.</summary>
    private static double? BoundAt(IReadOnlyList<double>? bounds, int index) =>
        bounds is { Count: > 0 } ? bounds[Math.Min(index, bounds.Count - 1)] : null;

    /// <summary>Separate numeric components for independent editing.</summary>
    private static string[] SplitComponents(string text, int count)
    {
        string[] source = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] result = new string[count];
        for (int i = 0; i < count; i++) result[i] = i < source.Length ? source[i] : "0";
        return result;
    }

    /// <summary>Parse a numeric parameter using the editor format.</summary>
    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>Format a compact number for the inspector.</summary>
    private static string CompactNumber(double value) => value.ToString("G6", CultureInfo.InvariantCulture);

    /// <summary>Display a value outside an active text edit.</summary>
    private static string PassiveNumber(string text) =>
        TryNumber(text, out double value) ? CompactNumber(value) : text;

    /// <summary>Parse a numeric field or retain the supplied fallback.</summary>
    private static double Number(string text, double fallback) => TryNumber(text, out double value) ? value : fallback;

    /// <summary>Decode the parameter as a color value.</summary>
    private static RgbaColor ColorValue(string text, RgbaColor fallback) =>
        InspectorColorMath.TryParseColor(text, out var color) ? InspectorColorMath.Clamp(color) : fallback;

    /// <summary>Present keyframe controls for the current field.</summary>
    private void AddKeys(KeyField target, IReadOnlyList<EffectKey> keys, bool locked, string hint, Action<EffectKey> select,
        Action<Rational, CurveMode> set, Action<Rational> remove, StackPanel? container = null,
        bool collapseEmpty = false)
    {
        container ??= effectStack;
        string timeLabel = hint == Labels.SequenceTime ?
            Labels.Translate("avalonia.KeySequenceSeconds", Labels.Chinese ? "序列时间（秒）" : "Sequence time (seconds)") :
            Labels.Translate("avalonia.KeyMediaSeconds", Labels.Chinese ? "素材时间（秒）" : "Media time (seconds)");
        string interpolationLabel = Labels.Translate("avalonia.KeyInterpolation", Labels.Chinese ? "插值方式" : "Interpolation");
        string timeHint = Labels.Translate("avalonia.KeyTimeHint", Labels.Chinese ? "秒，例如 0.5 或 1/2" : "Seconds, e.g. 0.5 or 1/2");
        var editor = ParameterRow(timeLabel, "Keyframe");
        editor.Children.OfType<TextBlock>().Last().Text = interpolationLabel;
        var time = editor.Children.OfType<TextBox>().Single();
        var curve = editor.Children.OfType<ComboBox>().Single();
        var write = editor.Children.OfType<Button>().Single();
        time.IsEnabled = curve.IsEnabled = write.IsEnabled = !locked;
        ToolTip.SetTip(time, $"{timeLabel} · {timeHint}");
        AutomationProperties.SetName(time, timeLabel);
        curve.ItemsSource = Labels.Curves;
        curve.SelectedIndex = 1;
        ToolTip.SetTip(curve, interpolationLabel);
        AutomationProperties.SetName(curve, interpolationLabel);
        ToolTip.SetTip(write, Labels.SetKey);
        write.Click += (_, _) => Try(() =>
            set(Oak.Application.KeyTime.Parse(time.Text), (CurveMode)curve.SelectedIndex));
        var actions = new WrapPanel { Children = { RegisterKeyField(target, locked, keys, set) } };
        container.Children.Add(actions);
        if (collapseEmpty && keys.Count == 0)
        {
            var reveal = new Avalonia.Controls.Primitives.ToggleButton
            {
                Content = "◇", HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 32, MinHeight = 32, Padding = new Thickness(6, 2),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            var caption = Labels.Translate("avalonia.Keyframes", Local("关键帧", "Keyframes"));
            AutomationProperties.SetName(reveal, caption);
            ToolTip.SetTip(reveal, caption);
            // Keep the disclosure arrow and editor visibility in sync.
            void ShowEditor(bool show)
            {
                reveal.Content = (show ? "▾ " : "▸ ") + caption;
                editor.IsVisible = show;
            }
            reveal.IsCheckedChanged += (_, _) => ShowEditor(reveal.IsChecked == true);
            ShowEditor(false);
            actions.Children.Add(reveal);
        }
        container.Children.Add(editor);
        foreach (var key in keys)
        {
            string at = KeyTime.Format(key.Time);
            var read = ActionButton($"{at}   {key.Value}", () =>
            {
                time.Text = at;
                select(key);
                curve.SelectedIndex = (int)key.Mode;
            });
            read.MinWidth = 0;
            read.HorizontalAlignment = HorizontalAlignment.Stretch;
            read.HorizontalContentAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(read, $"{timeLabel} {at}, {key.Value}");
            ToolTip.SetTip(read, $"{at}   {key.Value}");
            var delete = ActionButton("×", () => remove(key.Time), Labels.DeleteKey);
            delete.IsEnabled = !locked;
            var row = ParameterRow(timeLabel, "SavedKey");
            Grid.SetColumn(delete, 1);
            row.Children.Add(read);
            row.Children.Add(delete);
            container.Children.Add(row);
        }
    }
}
