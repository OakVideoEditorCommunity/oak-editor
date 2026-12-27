using Avalonia.Controls;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Check which clips participate in loudness analysis.</summary>
    private void VerifyLoudnessScope()
    {
        // Resolve a clip for the scope fixture.
        static TimelineBlock Clip(ulong id) => new(id, "Clip", new(0, 1), new(1, 1), true);
        TimelineTrack picture = new(10, TrackMedia.Video, 0, [Clip(1)], false, false, false);
        TimelineTrack sound = new(20, TrackMedia.Audio, 0, [Clip(2), Clip(3)], false, false, false);
        TimelineTrack[] tracks = [picture, sound];
        if (LoudnessClip(tracks, [1, 2]) != 2 || LoudnessClip(tracks, [2, 1]) != 2 ||
            LoudnessClip(tracks, [1]) != null || LoudnessClip(tracks, [2, 3]) != null ||
            LoudnessClip([sound with { Locked = true }], [2]) != null)
            throw new Exception("Ambiguous loudness clip selection");

        // The tracks fixture has one linked pair. Verify the dialog, including
        // the disabled state and clearing the previous master measurement.
        timeline.SelectClips(true);
        LoudnessDialog();
        var dialog = OwnedWindows.Single();
        try
        {
            dialog.UpdateLayout();
            var controls = dialog.GetVisualDescendants().OfType<Control>().ToArray();
            var scope = controls.OfType<ComboBox>().Single(c => Equals(c.Tag, "loudness-scope"));
            var measure = controls.OfType<Button>().Single(c => Equals(c.Tag, "loudness-measure"));
            var result = controls.OfType<TextBlock>().Single(c => Equals(c.Tag, "loudness-measurement"));
            if (!scope.IsEnabled || !measure.IsEnabled) throw new Exception("Missing loudness scopes");
            result.Text = "Master";
            scope.SelectedIndex = 1;
            if (measure.IsEnabled || !string.IsNullOrEmpty(result.Text)) throw new Exception("Master result in clip scope");
            scope.SelectedIndex = 0;
            if (!measure.IsEnabled) throw new Exception("Master measurement disabled");
        }
        finally
        {
            dialog.Close();
            timeline.SelectClips(false);
        }
        Console.WriteLine("LOUDNESS_SCOPE_OK");
    }
}
