using Avalonia.Automation;
using Avalonia.Controls;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Configure the external audio source feeding a sidechain.</summary>
    private StackPanel SidechainControl(AudioChain chain, int index)
    {
        var selectedTrack = chain.Effects[index].SidechainTrack;
        if (selectedTrack == 0) selectedTrack = null;
        var choices = SidechainOptions.Create(document.SidechainTracks(chain), chain.Track, selectedTrack,
            Labels.Accumulator, Labels.MissingSidechain);
        int current = Array.FindIndex(choices, choice => choice.Id == selectedTrack);
        var picker = new ComboBox
        {
            ItemsSource = choices.Select(choice => choice.Label).ToArray(), SelectedIndex = current,
            MaxWidth = 220, IsEnabled = !chain.Locked
        };
        AutomationProperties.SetName(picker, Labels.Sidechain);
        ToolTip.SetTip(picker, Labels.Sidechain);
        picker.SelectionChanged += (_, _) =>
        {
            int choice = picker.SelectedIndex;
            if (choice < 0 || choice >= choices.Length || choice == current || audioChain != chain || chain.Locked) return;
            Try(() => ChangeAudio(() => document.SetSidechain(chain, index, choices[choice].Id)));
            if (audioChain == chain) picker.SelectedIndex = current;
        };
        return Field(Labels.Sidechain, picker);
    }
}
