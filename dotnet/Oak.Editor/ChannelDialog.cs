using Avalonia.Controls.Primitives;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private sealed record ChannelPresetChoice(string Name, Func<AudioRouting>? Routing)
    {
        /// <summary>Display the channel choice by its user-facing label.</summary>
        public override string ToString() => Name;
    }

    /// <summary>Open routing for the selected source.</summary>
    private void EditChannels(Footage item)
    {
        EnsureApplied();
        var dialog = ChannelDialog(item, document.AudioRouting(item.Id), routing =>
            Change(() => document.SetAudioRouting(item.Id, routing)));
        _ = dialog.ShowDialog(this);
    }

    /// <summary>Edit a preset or custom input-to-output matrix.</summary>
    private static Window ChannelDialog(Footage item, AudioRouting current, Action<AudioRouting> commit)
    {
        ChannelPresets.Validate(current);
        var culture = CultureInfo.CurrentCulture;
        string inputName = Labels.Translate("ui.ChannelDialog.input", "Input");
        string outputName = Labels.Translate("ui.ChannelDialog.output", "Output");
        var window = new Oak.Views.ChannelRoutingView { DataContext = new Oak.Views.DialogHeading($"{Labels.Translate("ui.ChannelDialog.channel_routing", "Channel routing")} · {System.IO.Path.GetFileName(item.Path)}"), Background = Panels.Surface };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var inputCount = new TextBox { Text = current.Inputs.ToString(culture), Width = 72 };
        var outputCount = new TextBox { Text = current.Outputs.ToString(culture), Width = 72 };
        var automatic = new CheckBox { Content = Labels.Translate("ui.ChannelDialog.automatic_routing", "Automatic routing") };
        var matrix = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        var gainCells = new TextBox[0, 0];
        var gains = current.Gains.ToArray();
        int inputs = current.Inputs, outputs = current.Outputs;
        bool updating = false;

        // Resolve channel editor terminology in the active language.
        TextBlock Text(string value, bool muted = false) => new()
        {
            Text = value, Foreground = muted ? Panels.Muted : Panels.Text,
            TextWrapping = TextWrapping.Wrap
        };

        var presetChoices = new List<ChannelPresetChoice>
        {
            new(Labels.Translate("ui.ChannelDialog.custom", "Custom"), null),
            new(Labels.Translate("ui.ChannelDialog.mix_to_mono", "Mix to mono"), () => new AudioRouting(inputs, 1, Enumerable.Repeat(1d / inputs, inputs).ToArray(), false)),
            new(Labels.Translate("ui.ChannelDialog.stereo", "Stereo"), () => inputs == 1 ? ChannelPresets.Create(ChannelPreset.MonoDuplicate) : ChannelPresets.Identity(inputs, 2)),
            new(Labels.Translate("ui.ChannelDialog.quad", "Quad"), () => ChannelPresets.Create(ChannelPreset.Quad)),
            new("5.1", () => ChannelPresets.Create(ChannelPreset.Surround51)),
            new("7.1", () => ChannelPresets.Create(ChannelPreset.Surround71)),
            new(Labels.Translate("ui.ChannelDialog.identity", "Identity"), () => ChannelPresets.Identity(inputs, outputs)),
            new(Labels.Translate("ui.ChannelDialog.mute_all", "Mute all"), () => ChannelPresets.Mute(inputs, outputs))
        };
        if (inputs > 1)
        {
            presetChoices.Add(new(Labels.Translate("ui.ChannelDialog.left_only", "Left only"), () => ChannelPresets.Create(ChannelPreset.LeftSoloDuplicate)));
            presetChoices.Add(new(Labels.Translate("ui.ChannelDialog.right_only", "Right only"), () => ChannelPresets.Create(ChannelPreset.RightSoloDuplicate)));
            presetChoices.Add(new(Labels.Translate("ui.ChannelDialog.swap_stereo", "Swap stereo"), () => ChannelPresets.Create(ChannelPreset.StereoSwap)));
        }
        else presetChoices.Add(new(Labels.Translate("ui.ChannelDialog.duplicate_mono_to_stereo", "Duplicate mono to stereo"), () => ChannelPresets.Create(ChannelPreset.MonoDuplicate)));
        var presets = new ComboBox { ItemsSource = presetChoices, SelectedIndex = 0, MinWidth = 190 };
        AutomationProperties.SetName(presets, Labels.Translate("ui.ChannelDialog.preset", "Preset"));
        AutomationProperties.SetName(inputCount, Labels.Translate("ui.ChannelDialog.input_channels", "Input channels"));
        AutomationProperties.SetName(outputCount, Labels.Translate("ui.ChannelDialog.output_channels", "Output channels"));

        // Enable manual controls only for a custom layout.
        void SetCustomEnabled()
        {
            bool enabled = automatic.IsChecked != true;
            inputCount.IsReadOnly = true;
            outputCount.IsEnabled = matrix.IsEnabled = enabled;
        }

        // Reflect a manual matrix change in the preset selector.
        void MarkCustom()
        {
            if (!updating) presets.SelectedIndex = 0;
        }

        // Recreate gain cells for the current input and output counts.
        void Rebuild()
        {
            matrix.Children.Clear();
            matrix.ColumnDefinitions = new(string.Join(",", Enumerable.Repeat("Auto", inputs + 1)));
            matrix.RowDefinitions = new(string.Join(",", Enumerable.Repeat("Auto", outputs + 1)));
            var corner = Text(Labels.Translate("ui.ChannelDialog.output_input", "Output ↓ / Input →"), muted: true);
            corner.VerticalAlignment = VerticalAlignment.Center;
            matrix.Children.Add(corner);
            for (int input = 0; input < inputs; input++)
            {
                var label = Text($"{inputName} {input + 1}", muted: true);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(label, input + 1);
                matrix.Children.Add(label);
            }
            gainCells = new TextBox[outputs, inputs];
            var labels = ChannelPresets.OutputLabels(outputs);
            for (int output = 0; output < outputs; output++)
            {
                var label = Text($"{outputName} {output + 1} · {labels[output]}", muted: true);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(0, 0, 5, 0);
                Grid.SetRow(label, output + 1);
                matrix.Children.Add(label);
                for (int input = 0; input < inputs; input++)
                {
                    int row = output, column = input;
                    var cell = new TextBox
                    {
                        Text = gains[output * inputs + input].ToString("G", culture),
                        Width = 64, MinWidth = 52, HorizontalContentAlignment = HorizontalAlignment.Center
                    };
                    AutomationProperties.SetName(cell, $"{outputName} {output + 1} / {inputName} {input + 1}");
                    cell.TextChanged += (_, _) =>
                    {
                        if (updating || row >= outputs || !ReferenceEquals(cell, gainCells[row, column])) return;
                        if (TryGain(cell.Text, out double gain))
                        {
                            if (gain == gains[row * inputs + column]) return;
                            gains[row * inputs + column] = gain;
                        }
                        MarkCustom();
                    };
                    Grid.SetRow(cell, output + 1);
                    Grid.SetColumn(cell, input + 1);
                    matrix.Children.Add(cell);
                    gainCells[output, input] = cell;
                }
            }
        }

        // Validate channel dimensions before resizing the matrix.
        bool TryReadCounts(out int nextInputs, out int nextOutputs)
        {
            nextInputs = current.Inputs;
            return int.TryParse(outputCount.Text, NumberStyles.Integer, culture, out nextOutputs) &&
                nextOutputs is >= 1 and <= 8;
        }

        // Resize the matrix while preserving overlapping routes.
        void ResizeFromFields()
        {
            if (updating || !TryReadCounts(out int nextInputs, out int nextOutputs) ||
                nextInputs == inputs && nextOutputs == outputs) return;
            var next = ChannelPresets.Resize(new(inputs, outputs, gains.ToArray(), false), nextInputs, nextOutputs);
            outputs = nextOutputs;
            gains = next.Gains;
            updating = true;
            try { Rebuild(); }
            finally { updating = false; }
            MarkCustom();
        }

        // Populate the grid from the selected routing preset.
        void Load(AudioRouting routing)
        {
            updating = true;
            try
            {
                outputs = routing.Outputs;
                gains = routing.Gains.ToArray();
                inputCount.Text = inputs.ToString(culture);
                outputCount.Text = outputs.ToString(culture);
                automatic.IsChecked = routing.Automatic;
                Rebuild();
            }
            finally { updating = false; }
            SetCustomEnabled();
        }

        inputCount.TextChanged += (_, _) => ResizeFromFields();
        outputCount.TextChanged += (_, _) => ResizeFromFields();
        automatic.IsCheckedChanged += (_, _) => SetCustomEnabled();
        presets.SelectionChanged += (_, _) =>
        {
            if (updating || presets.SelectedItem is not ChannelPresetChoice { Routing: not null } choice)
                return;
            error.Text = null;
            var chosen = choice.Routing();
            if (chosen.Inputs != inputs)
                chosen = ChannelPresets.Resize(chosen, inputs, chosen.Outputs);
            Load(chosen);
        };

        // Collect and validate gains before applying a new matrix.
        AudioRouting ReadRouting()
        {
            if (automatic.IsChecked == true) return current with { Automatic = true };
            if (!TryReadCounts(out int nextInputs, out int nextOutputs))
            {
                outputCount.Focus();
                throw new ArgumentException(Labels.Translate("ui.ChannelDialog.output_channel_counts_must_be_integers", "Output channel counts must be integers from 1 through 8."));
            }
            if (nextInputs != inputs || nextOutputs != outputs) ResizeFromFields();
            var result = new double[checked(inputs * outputs)];
            for (int output = 0; output < outputs; output++)
                for (int input = 0; input < inputs; input++)
                {
                    var cell = gainCells[output, input];
                    if (!TryGain(cell.Text, out double gain))
                    {
                        cell.Focus();
                        throw new ArgumentException(Labels.Translate("ui.ChannelDialog.every_gain_must_be_a_finite", "Every gain must be a finite number from -4 through 4."));
                    }
                    result[output * inputs + input] = gain;
                }
            return new(inputs, outputs, result, automatic.IsChecked == true);
        }

        // Parse one routing coefficient without accepting invalid numeric values.
        bool TryGain(string? text, out double gain) =>
            double.TryParse(text, NumberStyles.Float, culture, out gain) &&
            double.IsFinite(gain) && gain is >= ChannelPresets.MinimumGain and <= ChannelPresets.MaximumGain;

        var reset = new Button { Content = Labels.Translate("ui.ChannelDialog.reset_to_automatic", "Reset to automatic") };
        reset.Click += (_, _) =>
        {
            MarkCustom();
            Load(ChannelPresets.Identity(inputs, Math.Min(inputs, 8)) with { Automatic = true });
            error.Text = null;
        };
        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel") };
        cancel.Click += (_, _) => window.Close();
        var ok = new Button { Content = Labels.Translate("ui.Cameras.ok", "OK"), IsDefault = true };
        ok.Click += (_, _) =>
        {
            try { commit(ReadRouting()); window.Close(); }
            catch (Exception exception) { error.Text = exception.Message; }
        };

        var counts = new WrapPanel
        {
            Children =
            {
                Field(Labels.Translate("ui.ChannelDialog.input_channels", "Input channels"), inputCount),
                Field(Labels.Translate("ui.ChannelDialog.output_channels", "Output channels"), outputCount)
            }
        };
        var matrixBorder = new Border
        {
            BorderBrush = Panels.NodeBorder, BorderThickness = new Thickness(1),
            Background = Panels.NodeCard, Padding = new Thickness(8), Child = matrix
        };
        window.Fields.Children.Insert(0, Text(Labels.Translate("ui.ChannelDialog.gains_are_arranged_by_output_row", "Gains are arranged by output row and input column. Signed gains support mute, reordering, and weighted mixes."), muted: true));
        window.Fields.Children.Insert(1, Field(Labels.Translate("ui.ChannelDialog.preset", "Preset"), presets));
        window.Fields.Children.Insert(2, counts);
        window.Fields.Children.Insert(3, new WrapPanel { Children = { automatic, reset } });
        window.Fields.Children.Insert(4, Text(Labels.Translate("ui.ChannelDialog.routing_applies_to_the_entire_source", "Routing applies to the entire source. Stereo preview and export mix multichannel audio down to left and right."), muted: true));
        window.Fields.Children.Insert(5, new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = matrixBorder });
        window.Fields.Children.Insert(6, error);
        window.Fields.Children.Insert(7, Row(ok, cancel));
        Load(current);
        return window;
    }
}
