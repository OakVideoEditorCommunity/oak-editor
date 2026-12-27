using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Prompt for a new project title.</summary>
    private void RenameProject() => AskValue(Labels.Translate("ui.MediaBrowser.rename_project", "Rename project"), document.ProjectName, name =>
    {
        EnsureApplied();
        if (name == document.ProjectName) return;
        if (HasWriterLease) _ = RenameLiveProject(name);
        else
        {
            Change(() => document.RenameCopy(name));
            Title = $"{name} — {Labels.WindowTitle}";
        }
    });

    // Library names belong to the row, independently of the OVE snapshot.
    // Flush earlier edits before comparing the revision under the writer lease.
    /// <summary>Rename the working project in its connected library.</summary>
    private async Task RenameLiveProject(string name)
    {
        var owner = writerSession;
        var previous = document.ProjectName;
        if (targetLibrary is not { } target || !HasWriterLease) return;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (pendingCommit != null && !await pendingCommit || owner != writerSession) return;
            await ApplyRow(target, "rename-live", liveRevision.Uuid, null, name, previous, liveRevision, owner);
            if (owner != writerSession || windowClosed) return;
            document.AcknowledgeLibraryName(name);
            Title = $"{name} — {Labels.WindowTitle}";
            DrawBrowser();
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    /// <summary>Collect properties for a new sequence.</summary>
    private void NewSequenceDialog()
    {
        EnsureApplied();
        transport.Stop();
        var initial = selected ?? DefaultFormat;
        var names = document.Sequences.Select(sequence => sequence.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var defaultName = Labels.SequenceName;
        var space = defaultName.LastIndexOf(' ');
        var prefix = space > 0 && int.TryParse(defaultName[(space + 1)..], out _)
            ? defaultName[..space] : defaultName;
        for (var suffix = 2; names.Contains(defaultName); suffix++) defaultName = $"{prefix} {suffix}";

        var dialog = new Oak.Views.NewSequenceView
        {
            DataContext = new Oak.Views.FormatDialogModel(Labels.Create,
                Labels.Create, Labels.Discard, false),
            Background = Panels.Surface
        };
        var name = dialog.NameInput;
        name.Text = defaultName;
        var w = dialog.WidthInput;
        w.Text = initial.Width.ToString();
        var h = dialog.HeightInput;
        h.Text = initial.Height.ToString();
        var n = dialog.NumeratorInput;
        n.Text = initial.FrameRate.Numerator.ToString();
        var d = dialog.DenominatorInput;
        d.Text = initial.FrameRate.Denominator.ToString();
        var fields = dialog.Interlace;
        fields.IsChecked = initial.Interlaced;
        var resolutionPreset = dialog.ResolutionInput;
        resolutionPreset.ItemsSource = PropertyDetails.ResolutionPresets();
        resolutionPreset.SelectedIndex = PropertyDetails.ResolutionIndex(initial.Width, initial.Height);
        var frameRatePreset = dialog.RateInput;
        frameRatePreset.ItemsSource = PropertyDetails.FrameRatePresets();
        frameRatePreset.SelectedIndex = PropertyDetails.FrameRateIndex(initial.FrameRate);
        var sources = document.Sources.Where(source => source.Width > 0 && source.Height > 0 &&
            source.Rate.Numerator > 0 && source.Rate.Denominator > 0).ToArray();
        var sourceItems = new List<string> { Labels.Translate("ui.SequencePropertiesDialog.select_media", "Select media…") };
        sourceItems.AddRange(sources.Select(source =>
        {
            var file = Path.GetFileName(source.Path);
            var label = file.Length == 0 ? $"{Labels.Translate("ui.ProjectSettings.source", "Source")} {source.Id}" : file;
            return $"{label} · {source.Width} × {source.Height} · {PropertyDetails.Fps(source.Rate)}";
        }));
        var sourcePreset = dialog.MatchInput;
        sourcePreset.ItemsSource = sourceItems;
        sourcePreset.SelectedIndex = 0;

        var updating = false;
        resolutionPreset.SelectionChanged += (_, _) =>
        {
            if (updating || resolutionPreset.SelectedItem is not PropertyDetails.ResolutionPreset preset ||
                preset.Width == 0) return;
            updating = true;
            try
            {
                w.Text = preset.Width.ToString();
                h.Text = preset.Height.ToString();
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
                n.Text = preset.Rate.Numerator.ToString();
                d.Text = preset.Rate.Denominator.ToString();
            }
            finally { updating = false; }
        };
        sourcePreset.SelectionChanged += (_, _) =>
        {
            var index = sourcePreset.SelectedIndex - 1;
            if (index < 0 || index >= sources.Length) return;
            var source = sources[index];
            w.Text = source.Width.ToString();
            h.Text = source.Height.ToString();
            n.Text = source.Rate.Numerator.ToString();
            d.Text = source.Rate.Denominator.ToString();
        };
        w.TextChanging += (_, _) => MatchResolutionPreset();
        h.TextChanging += (_, _) => MatchResolutionPreset();
        n.TextChanging += (_, _) => MatchFrameRatePreset();
        d.TextChanging += (_, _) => MatchFrameRatePreset();
        // Reflect dimension edits in the preset selector.
        void MatchResolutionPreset()
        {
            if (updating) return;
            updating = true;
            try
            {
                resolutionPreset.SelectedIndex = int.TryParse(w.Text, out int width) &&
                    int.TryParse(h.Text, out int height) ? PropertyDetails.ResolutionIndex(width, height) : 0;
            }
            finally { updating = false; }
        }
        // Reflect rate edits in the preset selector.
        void MatchFrameRatePreset()
        {
            if (updating) return;
            updating = true;
            try
            {
                frameRatePreset.SelectedIndex = long.TryParse(n.Text, out long numerator) &&
                    long.TryParse(d.Text, out long denominator)
                        ? PropertyDetails.FrameRateIndex(new Rational(numerator, denominator)) : 0;
            }
            catch (ArgumentOutOfRangeException) { frameRatePreset.SelectedIndex = 0; }
            finally { updating = false; }
        }

        var error = dialog.ErrorMessage;
        var ok = dialog.Confirm;
        var cancel = dialog.Dismiss;
        dialog.MaxHeight = Math.Max(320, Bounds.Height - 40);
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) =>
        {
            try
            {
                var label = name.Text?.Trim();
                if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException(
                    Labels.Translate("ui.NewProjectDialog.enter_a_sequence_name", "Enter a sequence name."));
                if (!int.TryParse(w.Text, out int width) || !int.TryParse(h.Text, out int height) ||
                    width <= 0 || height <= 0 || !long.TryParse(n.Text, out long numerator) ||
                    !long.TryParse(d.Text, out long denominator) || numerator <= 0 || denominator <= 0)
                    throw new ArgumentException(Labels.Translate("ui.NewProjectDialog.enter_a_valid_width_height_and", "Enter a valid width, height and frame rate."));
                var format = new Sequence(0, label, width, height, new Rational(numerator, denominator),
                    fields.IsChecked == true);
                Change(() => selection = document.Create(format));
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        _ = dialog.ShowDialog(this);
    }

    /// <summary>Rename the targeted sequence independently of selection.</summary>
    private void RenameSequence(Sequence seq) => AskValue(Labels.Translate("ui.SequencePropertiesDialog.rename_sequence", "Rename sequence"), seq.Name,
        name => { if (name != seq.Name) Change(() => document.Apply(seq with { Name = name })); });

    // Edit by persistent sequence id. Opening this dialog must not switch the active timeline.
    /// <summary>Edit properties for the requested sequence.</summary>
    private void EditSequenceProperties(Sequence seq, Window? owner = null, Action<Sequence>? refresh = null)
    {
        EnsureApplied();
        transport.Stop();
        var dialog = new Oak.Views.EditSequenceView
        {
            DataContext = new Oak.Views.FormatDialogModel(Labels.Translate("ui.SequencePropertiesDialog.sequence_properties", "Sequence properties"),
                Labels.Translate("ui.Cameras.ok", "OK"), Labels.Translate("ui.CameraWizard.cancel", "Cancel"), true),
            Background = Panels.Surface
        };
        var name = dialog.NameInput;
        name.Text = seq.Name;
        var w = dialog.WidthInput;
        w.Text = seq.Width.ToString();
        var h = dialog.HeightInput;
        h.Text = seq.Height.ToString();
        var n = dialog.NumeratorInput;
        n.Text = seq.FrameRate.Numerator.ToString();
        var d = dialog.DenominatorInput;
        d.Text = seq.FrameRate.Denominator.ToString();
        var fields = dialog.Interlace;
        fields.IsChecked = seq.Interlaced;
        var error = dialog.ErrorMessage;
        var ok = dialog.Confirm;
        var cancel = dialog.Dismiss;
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) =>
        {
            try
            {
                var label = name.Text?.Trim();
                ArgumentException.ThrowIfNullOrWhiteSpace(label);
                var updated = new Sequence(seq.Id, label, int.Parse(w.Text!), int.Parse(h.Text!),
                    new Rational(int.Parse(n.Text!), int.Parse(d.Text!)), fields.IsChecked == true);
                if (updated != seq) Change(() => document.Apply(updated));
                dialog.Close();
                refresh?.Invoke(updated);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        _ = dialog.ShowDialog(owner ?? this);
    }
}
