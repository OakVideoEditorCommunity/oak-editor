using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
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

        var name = new TextBox { Text = defaultName, Name = "sequence-name" };
        TextBox Number(long value) => new() { Text = value.ToString(), Width = 156 };
        var w = Number(initial.Width);
        var h = Number(initial.Height);
        var n = Number(initial.FrameRate.Numerator);
        var d = Number(initial.FrameRate.Denominator);
        var resolutionPreset = new ComboBox
        {
            ItemsSource = PropertyDetails.ResolutionPresets(),
            SelectedIndex = PropertyDetails.ResolutionIndex(initial.Width, initial.Height),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var frameRatePreset = new ComboBox
        {
            ItemsSource = PropertyDetails.FrameRatePresets(),
            SelectedIndex = PropertyDetails.FrameRateIndex(initial.FrameRate),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var fields = new CheckBox { Content = Labels.Interlaced, IsChecked = initial.Interlaced };
        var sources = document.Sources.Where(source => source.Width > 0 && source.Height > 0 &&
            source.Rate.Numerator > 0 && source.Rate.Denominator > 0).ToArray();
        var sourceItems = new List<string> { Labels.Translate("ui.SequencePropertiesDialog.select_media", "Select media…") };
        sourceItems.AddRange(sources.Select(source =>
        {
            var file = Path.GetFileName(source.Path);
            var label = file.Length == 0 ? $"{Labels.Translate("ui.ProjectSettings.source", "Source")} {source.Id}" : file;
            return $"{label} · {source.Width} × {source.Height} · {PropertyDetails.Fps(source.Rate)}";
        }));
        var sourcePreset = new ComboBox
        {
            ItemsSource = sourceItems, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };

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

        var error = new TextBlock { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var ok = new Button { Content = Labels.Create, IsDefault = true };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true };
        var buttons = Row(cancel, ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12, Children =
            {
                Field(Labels.Name, name),
                Field(Labels.Translate("ui.NewProjectDialog.resolution_preset", "Resolution preset"), resolutionPreset),
                Row(Field(Labels.Width, w), Field(Labels.Height, h)),
                Field(Labels.Translate("ui.NewProjectDialog.frame_rate_preset", "Frame rate preset"), frameRatePreset),
                Row(Field(Labels.Numerator, n), Field(Labels.Denominator, d)),
                fields,
                Field(Labels.Translate("ui.SequencePropertiesDialog.match_project_media", "Match project media"), sourcePreset),
                error, buttons
            }
        };
        var dialog = new Window
        {
            Title = Labels.Create, Width = 480, MinWidth = 440, SizeToContent = SizeToContent.Height,
            Background = Panels.Surface, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = content }
        };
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

    private void RenameSequence(Sequence seq) => AskValue(Labels.Translate("ui.SequencePropertiesDialog.rename_sequence", "Rename sequence"), seq.Name,
        name => { if (name != seq.Name) Change(() => document.Apply(seq with { Name = name })); });

    // Edit by persistent sequence id. Opening this dialog must not switch the active timeline.
    private void EditSequenceProperties(Sequence seq, Window? owner = null, Action<Sequence>? refresh = null)
    {
        EnsureApplied();
        transport.Stop();
        var name = new TextBox { Text = seq.Name, Name = "sequence-name" };
        TextBox Number(long value) => new() { Text = value.ToString(), Width = 156 };
        var w = Number(seq.Width);
        var h = Number(seq.Height);
        var n = Number(seq.FrameRate.Numerator);
        var d = Number(seq.FrameRate.Denominator);
        var fields = new CheckBox { Content = Labels.Translate("ui.SequencePropertiesDialog.interlaced", "Interlaced"), IsChecked = seq.Interlaced };
        var error = new TextBlock { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var ok = new Button { Content = Labels.Translate("ui.Cameras.ok", "OK"), IsDefault = true };
        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true };
        var buttons = Row(cancel, ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var dialog = new Window { Title = Labels.Translate("ui.SequencePropertiesDialog.sequence_properties", "Sequence properties"), Width = 440, MinWidth = 410,
            SizeToContent = SizeToContent.Height, Background = Panels.Surface,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = {
                Field(Labels.Name, name),
                Row(Field(Labels.Translate("ui.SequencePropertiesDialog.width", "Width"), w), Field(Labels.Translate("ui.SequencePropertiesDialog.height", "Height"), h)),
                Row(Field(Labels.Translate("ui.SequencePropertiesDialog.fps_numerator", "FPS numerator"), n), Field(Labels.Translate("ui.SequencePropertiesDialog.fps_denominator", "FPS denominator"), d)),
                fields, error, buttons } } };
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
