using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static bool SameKeyTime(Rational a, Rational b) =>
        (Int128)a.Numerator * b.Denominator == (Int128)b.Numerator * a.Denominator;

    private const ulong ClipMixTarget = ulong.MaxValue;

    /// <summary>Edit clip-wide gain, pan and fades separately from processor parameters.</summary>
    private StackPanel ClipMixPanel(AudioChain chain)
    {
        var panel = new StackPanel { Spacing = 4, IsEnabled = !chain.Locked };
        panel.Children.Add(new TextBlock { Text = Labels.ClipMix, FontWeight = FontWeight.Bold });
        // Pair a bounded numeric input with its label.
        (TextBox Box, Control Row) Number(string label, double value, AudioControl range, Action<double> write, bool enabled)
        {
            var box = new TextBox { Width = 120, Text = value.ToString("R", CultureInfo.InvariantCulture) };
            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, FormattableString.Invariant($"{label} [{range.Minimum}, {range.Maximum}]"));
            var apply = ActionButton("✓", () =>
            {
                double v = double.Parse(box.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
                range.Validate(v);
                ChangeAudio(() => write(v));
            }, label);
            apply.IsEnabled = enabled;
            var row = Field(label, Row(box, apply));
            panel.Children.Add(row);
            return (box, row);
        }
        var (gain, gainRow) = Number(Labels.ClipGain, chain.Gain, AudioChain.ClipGain,
            v => document.SetClipGain(chain, v), chain.GainAutomationAvailable && chain.GainKeys.Count == 0);
        parameterTargets[ClipMixTarget] = gain;
        if (!chain.GainAutomationAvailable)
        {
            gain.IsReadOnly = true;
            panel.Children.Add(new TextBlock { Text = Labels.UpdateGain, TextWrapping = TextWrapping.Wrap });
        }
        AddKeys(new(chain.Clip, ClipMixTarget, "gain", Labels.ClipGain, gainRow, false),
            chain.GainKeys, chain.Locked || !chain.GainAutomationAvailable, Labels.SequenceTime, key => gain.Text = key.Value,
            (time, mode) =>
            {
                double v = double.Parse(gain.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
                AudioChain.ClipGain.Validate(v);
                ChangeAudio(() => document.ClipGainKey(chain, time, v, mode));
            }, time => ChangeAudio(() => document.ClipGainKey(chain, time, null)), panel);
        Number(Labels.ClipPan, chain.Pan, AudioChain.ClipPan, v => document.SetClipPan(chain, v), true);

        // Format a rational fade duration for editing.
        TextBox Fade(string label, Rational value)
        {
            var box = new TextBox { Width = 120, Text = FormattableString.Invariant($"{value.Numerator}/{value.Denominator}") };
            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, label + " · 1/2");
            panel.Children.Add(Field(label, box));
            return box;
        }
        var fadeIn = Fade(Labels.FadeIn, chain.FadeIn);
        var fadeOut = Fade(Labels.FadeOut, chain.FadeOut);
        panel.Children.Add(ActionButton(Labels.ApplyFades, () =>
        {
            var a = FadeTime.Parse(fadeIn.Text);
            var b = FadeTime.Parse(fadeOut.Text);
            ChangeAudio(() => document.SetClipFades(chain, a, b));
        }, Labels.ApplyFades));
        return panel;
    }

    /// <summary>Populate clip controls followed by the ordered processor chain.</summary>
    private void DrawAudio(AudioChain chain)
    {
        effectStack.Children.Add(ClipMixPanel(chain));
        effectStack.Children.Add(new Separator());
        effectStack.Children.Add(new TextBlock { Text = Labels.AudioEffects, FontWeight = FontWeight.Bold });
        for (int i = 0; i < chain.Effects.Count; i++)
        {
            int index = i;
            var effect = chain.Effects[i];
            string title = Labels.AudioName(effect.Type);
            // Offer commands for the current processor index.
            StackPanel Actions()
            {
                var toggle = ActionButton(effect.Enabled ? "●" : "○",
                    () => ChangeAudio(() => document.EnableAudio(chain, index, !effect.Enabled)),
                    effect.Enabled ? Labels.Bypass : Labels.Activate);
                var delete = ActionButton("×", () => ChangeAudio(() => document.RemoveAudio(chain, index)), Labels.DeleteEffect);
                // Reorder the selected processor within the captured chain.
                Button Move(string text, int to, string hint)
                {
                    var button = ActionButton(text, () => ChangeAudio(() => document.MoveAudio(chain, index, to)), hint);
                    button.IsEnabled = to >= 0 && to < chain.Effects.Count;
                    return button;
                }
                var actions = Row(toggle, Move("↑", index - 1, Labels.Earlier), Move("↓", index + 1, Labels.Later), delete);
                foreach (var button in actions.Children.OfType<Button>()) button.Padding = new Thickness(6, 2);
                actions.IsEnabled = !chain.Locked;
                return actions;
            }
            effectStack.Children.Add(new TextBlock { Text = title });
            effectStack.Children.Add(Actions());
            if (effect.Type == AudioEffect.Ducking) effectStack.Children.Add(SidechainControl(chain, index));
            foreach (var control in AudioChain.Controls(effect.Type))
            {
                var box = new TextBox { Width = 120, Text = effect.Values[control.Id].ToString("R", CultureInfo.InvariantCulture) };
                string label = Labels.AudioParameter(effect.Type, control.Id);
                string range = FormattableString.Invariant($"{label} [{control.Minimum}, {control.Maximum}]");
                ToolTip.SetTip(box, range);
                AutomationProperties.SetName(box, label);
                var slider = new Slider
                {
                    Width = 120, Minimum = control.Minimum, Maximum = control.Maximum,
                    Value = effect.Values[control.Id]
                };
                ToolTip.SetTip(slider, range);
                AutomationProperties.SetName(slider, label);
                parameterTargets.TryAdd((ulong)i, box);
                // Build an editable processor parameter control.
                double Value()
                {
                    double value = double.Parse(box.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
                    control.Validate(value);
                    return value;
                }
                bool animated = effect.Keys.Count > 0;
                if (animated)
                {
                    var hint = Local("回车或拖动滑块，在播放头处写入关键帧", "Enter or drag to key at the playhead");
                    ToolTip.SetTip(box, hint);
                    ToolTip.SetTip(slider, hint);
                    label += " ◆";
                }
                bool committing = false;
                // Submit the current control value through the audio edit boundary.
                void Commit(double value)
                {
                    if (committing || audioChain != chain || chain.Locked) return;
                    if (animated)
                    {
                        var at = SequenceTime(ActiveSequence, sequenceViewer.Position);
                        var key = effect.Keys.FirstOrDefault(k => SameKeyTime(k.Time, at));
                        if (key != null && double.Parse(key.Value, CultureInfo.InvariantCulture) == value) return;
                        committing = true;
                        try { ChangeAudio(() => document.AudioKey(chain, index, at, value, key?.Mode ?? CurveMode.Linear)); }
                        finally { committing = false; }
                        return;
                    }
                    if (value == effect.Values[control.Id]) return;
                    committing = true;
                    try { ChangeAudio(() => document.SetAudioValue(chain, index, control.Id, value)); }
                    finally { committing = false; }
                }
                // Parse typed changes before committing them to the selected processor.
                void CommitText()
                {
                    if (audioChain == chain && !chain.Locked) Commit(Value());
                }
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    e.Handled = true;
                    Try(CommitText);
                };
                if (!animated) box.LostFocus += (_, _) => Try(CommitText);
                slider.ValueChanged += (_, _) => box.Text = slider.Value.ToString("R", CultureInfo.InvariantCulture);
                slider.AddHandler(PointerReleasedEvent, (_, e) =>
                {
                    if (e.InitialPressMouseButton == MouseButton.Left) Try(() => Commit(slider.Value));
                }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
                slider.AddHandler(KeyUpEvent, (_, e) =>
                {
                    if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                        Try(() => Commit(slider.Value));
                }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
                if (!animated) slider.LostFocus += (_, _) => Try(() => Commit(slider.Value));
                var field = Field(label, Row(box, slider));
                field.IsEnabled = !chain.Locked;
                effectStack.Children.Add(field);
                if (control.Id is "volume_in" or "panning_in")
                    AddKeys(new(chain.Clip, (ulong)index, control.Id, $"{index + 1}. {title} · {label}", field, false),
                        effect.Keys, chain.Locked, Labels.SequenceTime, key =>
                    {
                        box.Text = key.Value;
                        slider.Value = double.Parse(key.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    },
                        (time, mode) =>
                        {
                            var value = Value();
                            ChangeAudio(() => document.AudioKey(chain, index, time, value, mode));
                        }, time => ChangeAudio(() => document.AudioKey(chain, index, time, null)));
            }
        }
        DrawAudioNodeCanvas(chain);
    }
}
