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

    private Task<NewProjectSetup?> ShowNewProjectDialog(LibraryTarget target)
    {
        var dialog = new Window
        {
            Title = Labels.NewProject, Width = 460, MinWidth = 430, SizeToContent = SizeToContent.Height,
            Background = Panels.Surface, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var name = new TextBox { Name = "project-name", Text = Labels.Translate("ui.NewProjectDialog.untitled_project", "Untitled project") };
        // The library row is a sanitized, read-only display: remote locations
        // and credential-bearing strings never reveal secrets.
        string display = SafeLibraryDisplay(target.Path);
        var libraryName = new TextBox
        {
            Name = "library", IsReadOnly = true,
            Text = target.Remote ? Labels.Translate("ui.NewProjectDialog.remote_library", "Remote library")
                : display.Length == 0 ? Labels.Translate("ui.NewProjectDialog.active_library", "Active library") : Path.GetFileName(display)
        };
        ToolTip.SetTip(libraryName, display);
        var sequenceName = new TextBox { Name = "sequence-name", Text = Labels.SequenceName };
        var width = new TextBox { Name = "width", Text = "1920", Width = 86 };
        var height = new TextBox { Name = "height", Text = "1080", Width = 86 };
        var numerator = new TextBox { Name = "numerator", Text = "30", Width = 90 };
        var denominator = new TextBox { Name = "denominator", Text = "1", Width = 80 };
        var resolutionPreset = new ComboBox
        {
            ItemsSource = PropertyDetails.ResolutionPresets(),
            SelectedIndex = PropertyDetails.ResolutionIndex(1920, 1080),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var frameRatePreset = new ComboBox
        {
            ItemsSource = PropertyDetails.FrameRatePresets(),
            SelectedIndex = PropertyDetails.FrameRateIndex(new Rational(30, 1)),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var interlaced = new CheckBox { Content = Labels.Interlaced };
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
        TextBlock Section(string text) => new()
        {
            Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0)
        };
        var error = new TextBlock { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var ok = new Button { Content = Labels.Apply, IsDefault = true };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true };
        var buttons = Row(ok, cancel);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 10, Children =
            {
                Field(Labels.Translate("manager.new.project_name", Local("工程名称", "Project name")), name),
                Field(Labels.Translate("ui.NewProjectDialog.library", "Library"), libraryName),
                Section(Labels.Translate("ui.NewProjectDialog.initial_sequence", "Initial sequence")),
                Field(Labels.Translate("manager.new.sequence_name", Local("序列名称", "Sequence name")), sequenceName),
                Field(Labels.Translate("ui.NewProjectDialog.resolution_preset", "Resolution preset"), resolutionPreset),
                Row(Field(Labels.Width, width), Field(Labels.Height, height)),
                Field(Labels.Translate("ui.NewProjectDialog.frame_rate_preset", "Frame rate preset"), frameRatePreset),
                Row(Field(Labels.Numerator, numerator), Field(Labels.Denominator, denominator)),
                interlaced
            }
        };
        content.Children.Add(new TextBlock
            {
                Text = $"{Labels.Translate("ui.NewProjectDialog.working_space", "Working space")} · ACEScg", Opacity = .75
            });
        content.Children.Add(error);
        content.Children.Add(buttons);
        dialog.MaxHeight = Math.Max(320, Bounds.Height - 40);
        dialog.Content = new ScrollViewer { Content = content };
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
