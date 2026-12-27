using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // Choices collected by the shared New Project dialog. Name identifies the
    // new library row; the remaining fields seed its first sequence.
    internal sealed record NewProjectSetup(string Name, string SequenceName, int Width, int Height,
        Rational FrameRate, bool Interlaced);

    /// <summary>Collect initial project and sequence settings.</summary>
    private Task<NewProjectSetup?> ShowNewProjectDialog(LibraryTarget target)
    {
        var dialog = new Oak.Views.NewProjectView
        {
            DataContext = new Oak.Views.FormatDialogModel(Labels.NewProject, Labels.Apply, Labels.Discard, false),
            Background = Panels.Surface, MaxHeight = Math.Max(320, Bounds.Height - 40)
        };
        var name = dialog.ProjectInput;
        name.Text = Labels.Translate("ui.NewProjectDialog.untitled_project", "Untitled project");
        // Never expose credentials in the read-only library summary.
        string display = SafeLibraryDisplay(target.Path);
        var libraryName = dialog.LibraryInput;
        libraryName.Text = target.Remote ? Labels.Translate("ui.NewProjectDialog.remote_library", "Remote library")
            : display.Length == 0 ? Labels.Translate("ui.NewProjectDialog.active_library", "Active library") : Path.GetFileName(display);
        ToolTip.SetTip(libraryName, display);
        var sequenceName = dialog.SequenceInput;
        sequenceName.Text = Labels.SequenceName;
        var width = dialog.WidthInput;
        width.Text = "1920";
        var height = dialog.HeightInput;
        height.Text = "1080";
        var numerator = dialog.NumeratorInput;
        numerator.Text = "30";
        var denominator = dialog.DenominatorInput;
        denominator.Text = "1";
        var resolutionPreset = dialog.ResolutionInput;
        resolutionPreset.ItemsSource = PropertyDetails.ResolutionPresets();
        resolutionPreset.SelectedIndex = PropertyDetails.ResolutionIndex(1920, 1080);
        var frameRatePreset = dialog.RateInput;
        frameRatePreset.ItemsSource = PropertyDetails.FrameRatePresets();
        frameRatePreset.SelectedIndex = PropertyDetails.FrameRateIndex(new Rational(30, 1));
        var interlaced = dialog.Interlace;
        // Keep the numeric fields and presets consistent, mirroring the inspector.
        bool updating = false;
        resolutionPreset.SelectionChanged += (_, _) =>
        {
            if (updating || resolutionPreset.SelectedItem is not PropertyDetails.ResolutionPreset preset ||
                preset.Width == 0) return;
            updating = true;
            try
            {
                width.Text = preset.Width.ToString();
                height.Text = preset.Height.ToString();
            }
            finally { updating = false; }
        };
        frameRatePreset.SelectionChanged += (_, _) =>
        {
            if (updating || frameRatePreset.SelectedItem is not PropertyDetails.FrameRatePreset preset ||
                preset.Rate.Denominator == 0) return;
            updating = true;
            try
            {
                numerator.Text = preset.Rate.Numerator.ToString();
                denominator.Text = preset.Rate.Denominator.ToString();
            }
            finally { updating = false; }
        };
        width.TextChanging += (_, _) => MatchResolutionPreset();
        height.TextChanging += (_, _) => MatchResolutionPreset();
        numerator.TextChanging += (_, _) => MatchFrameRatePreset();
        denominator.TextChanging += (_, _) => MatchFrameRatePreset();
        // Match dimensions to a preset without recursively firing updates.
        void MatchResolutionPreset()
        {
            if (updating) return;
            updating = true;
            try
            {
                resolutionPreset.SelectedIndex = int.TryParse(width.Text, out int w) && int.TryParse(height.Text, out int h)
                    ? PropertyDetails.ResolutionIndex(w, h) : 0;
            }
            finally { updating = false; }
        }
        // Match the rational frame rate to its preset.
        void MatchFrameRatePreset()
        {
            if (updating) return;
            updating = true;
            try
            {
                frameRatePreset.SelectedIndex = long.TryParse(numerator.Text, out long n) && long.TryParse(denominator.Text, out long d)
                    ? PropertyDetails.FrameRateIndex(new Rational(n, d)) : 0;
            }
            catch (ArgumentOutOfRangeException) { frameRatePreset.SelectedIndex = 0; }
            finally { updating = false; }
        }
        var error = dialog.ErrorMessage;
        var ok = dialog.Confirm;
        var cancel = dialog.Dismiss;
        cancel.Click += (_, _) => dialog.Close(null);
        ok.Click += (_, _) =>
        {
            try
            {
                var label = name.Text?.Trim();
                if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException(Labels.Translate("ui.NewProjectDialog.enter_a_project_name", "Enter a project name."));
                if (label.Contains('\0')) throw new ArgumentException(
                    Labels.Translate("ui.NewProjectDialog.the_name_contains_invalid_characters", "The name contains invalid characters."));
                var sequenceLabel = sequenceName.Text?.Trim();
                if (string.IsNullOrWhiteSpace(sequenceLabel)) throw new ArgumentException(Labels.Translate("ui.NewProjectDialog.enter_a_sequence_name", "Enter a sequence name."));
                if (!int.TryParse(width.Text, out int w) || !int.TryParse(height.Text, out int h) || w <= 0 || h <= 0 ||
                    !long.TryParse(numerator.Text, out long n) || !long.TryParse(denominator.Text, out long d) || n <= 0 || d <= 0)
                    throw new ArgumentException(Labels.Translate("ui.NewProjectDialog.enter_a_valid_width_height_and", "Enter a valid width, height and frame rate."));
                dialog.Close(new NewProjectSetup(label, sequenceLabel, w, h, new Rational(n, d),
                    interlaced.IsChecked == true));
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        return dialog.ShowDialog<NewProjectSetup?>(this);
    }

    // Seed the initial sequence chosen in the dialog. Runs only while the row
    // created above is still the open, leased document, so the edit lands in
    // the new project; a replaced or busy row is left untouched.
    /// <summary>Apply the initial settings to the new project.</summary>
    private async Task ApplyNewProjectSetup(string id, NewProjectSetup setup)
    {
        if (document == null || !HasWriterLease || liveRevision.Uuid != id || windowClosed) return;
        try
        {
            var sequences = document.Sequences;
            if (sequences.Count == 0)
            {
                Change(() => selection = document.Create(new Sequence(0, setup.SequenceName, setup.Width,
                    setup.Height, setup.FrameRate, setup.Interlaced)), true);
            }
            else if (sequences.Count == 1)
            {
                var current = sequences[0];
                Change(() => document.Apply(current with
                {
                    Name = setup.SequenceName, Width = setup.Width, Height = setup.Height,
                    FrameRate = setup.FrameRate, Interlaced = setup.Interlaced
                }), true);
            }
            await SaveLive();
        }
        catch (Exception error) { status.Text = error.Message; }
    }
}
