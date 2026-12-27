using Avalonia;
using Avalonia.Controls;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Present audio device selection using the current preferences draft.</summary>
    private (TabItem Tab, Func<string> Output, Func<string> Input) AudioPreferences()
    {
        var output = new ComboBox { Tag = "output-device", MinWidth = 260 };
        var input = new ComboBox { Tag = "input-device", MinWidth = 260 };
        var note = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var refresh = new Button { Content = Labels.Translate("ui.AudioPreferences.refresh_devices", "Refresh devices") };
        var tab = new TabItem { Header = Labels.Translate("preferences.section.audio", "Audio"),
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 10, Children = {
                Field(Labels.Translate("preferences.audio.output", "Audio output device"), output),
                Field(Labels.Translate("preferences.audio.input", "Audio input device"), input),
                refresh, note } } };
        // Resolve the stored name corresponding to the selected device.
        string Selected(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ??
            (box == output ? preferences.OutputDevice : preferences.InputDevice);

        // Rebuild a device list while retaining the saved choice.
        void Fill(ComboBox box, string[] names)
        {
            string selected = Selected(box);
            var values = new List<ComboBoxItem>();
            // Add a display name and its underlying device identifier.
            void Add(string name, string label) => values.Add(new() { Tag = name, Content = label });
            Add("", box == output ? Labels.Translate("preferences.audio.default", "System default") :
                Labels.Translate("ui.AudioPreferences.input_disabled", "Input disabled"));
            foreach (string name in names.Distinct())
                if (name != "") Add(name, name);
            if (selected != "" && !names.Contains(selected))
                Add(selected, selected + Labels.Translate("ui.AudioPreferences.unavailable", " (unavailable)"));
            box.ItemsSource = values;
            box.SelectedIndex = values.FindIndex(item => Equals(item.Tag, selected));
        }

        // CPAL enumeration can block on a disconnected audio server. Defer
        // discovery until this tab is actually opened and keep the UI responsive.
        // Refresh available audio devices without committing preferences.
        async void Discover()
        {
            if (!refresh.IsEnabled) return;
            refresh.IsEnabled = false;
            note.Text = Labels.Reading;
            try
            {
                var devices = await Task.Run(() => (AudioOutput.DeviceNames(true), AudioOutput.DeviceNames(false)));
                Fill(output, devices.Item1);
                Fill(input, devices.Item2);
                note.Text = Labels.Translate("ui.AudioPreferences.changing_devices_stops_playback_unavailable_outputs", "Changing devices stops playback. Unavailable outputs fall back to the system default.");
            }
            catch (Exception error) { note.Text = error.Message; }
            finally { refresh.IsEnabled = true; }
        }
        refresh.Click += (_, _) => Discover();
        tab.PropertyChanged += (_, e) =>
        {
            if (e.Property == TabItem.IsSelectedProperty && tab.IsSelected && output.ItemsSource == null) Discover();
        };
        return (tab, () => Selected(output), () => Selected(input));
    }
}
