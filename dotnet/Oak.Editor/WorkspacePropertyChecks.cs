using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Verify metadata presented in the properties view.</summary>
    private void VerifyPropertyDetails()
    {
        var original = selected ?? throw new Exception("Missing property test sequence");
        right.Select(4);
        UpdateLayout();
        // Locate a displayed metadata field.
        string Detail(Control root, string label) => root.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Single(text => AutomationProperties.GetName(text) == label).Text ?? "";
        if (Detail(sequenceInformation, Labels.Duration) != Timecode.Format(0, original.FrameRate) ||
            Detail(sequenceInformation, Labels.FrameCount) != "0" ||
            !Detail(sequenceInformation, PropertyDetails.Text("宽高比", "Aspect ratio")).StartsWith("2:1", StringComparison.Ordinal) ||
            Detail(sequenceInformation, PropertyDetails.Text("字幕轨", "Caption tracks")) != "0")
            throw new Exception("Sequence property summary");

        resolutionPreset.SelectedIndex = PropertyDetails.ResolutionIndex(1280, 720);
        if (width.Text != "1280" || height.Text != "720") throw new Exception("Resolution preset fields");
        width.Text = "1279";
        if (resolutionPreset.SelectedIndex != 0) throw new Exception("Custom resolution selection");
        ResetSequenceFields(original);
        frameRatePreset.SelectedIndex = PropertyDetails.FrameRateIndex(new Rational(30000, 1001));
        if (numerator.Text != "30000" || denominator.Text != "1001") throw new Exception("Exact FPS preset fields");
        Apply();
        if (selected?.FrameRate.Numerator != 30000 || selected?.FrameRate.Denominator != 1001)
            throw new Exception("Exact FPS preset apply");
        undo.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (selected?.FrameRate.Numerator != original.FrameRate.Numerator ||
            selected?.FrameRate.Denominator != original.FrameRate.Denominator || numerator.Text != "30" || denominator.Text != "1")
            throw new Exception("Sequence preset undo");
        numerator.Text = "30000";
        denominator.Text = "1000";
        if (frameRatePreset.SelectedIndex != 0) throw new Exception("Custom FPS selection");
        ResetSequenceFields(original);

        var before = document.Settings;
        long revision = document.Revision;
        EditProjectSettings();
        var dialog = OwnedWindows.Single(window => window.Title == Local("项目属性", "Project properties"));
        try
        {
            dialog.UpdateLayout();
            dialog.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => Equals(box.Tag, "project-sequence")).SelectedIndex = 1;
            dialog.UpdateLayout();
            var values = dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(text => text.Text).ToArray();
            if (!values.Contains(document.ProjectName) || !values.Any(text => text?.Contains(original.Name, StringComparison.Ordinal) == true) ||
                dialog.GetVisualDescendants().OfType<ComboBox>().Count() != 5 ||
                !dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "ACEScg"))
                throw new Exception("Project property summary");
            dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Local("序列属性…", "Sequence properties…")))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var nested = dialog.OwnedWindows.Single();
            nested.UpdateLayout();
            if (nested.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "sequence-name").Text != original.Name)
                throw new Exception("Wrong nested sequence");
            nested.Close();
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
            var ok = buttons.SingleOrDefault(button => button.IsDefault);
            var cancel = buttons.SingleOrDefault(button => button.IsCancel);
            if (!Equals(ok?.Content, PropertyDetails.Text("确定", "OK")) ||
                !Equals(cancel?.Content, PropertyDetails.Text("取消", "Cancel")))
                throw new Exception("Project property actions");
            cancel!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (dialog.IsVisible || document.Settings != before || document.Revision != revision)
                throw new Exception("Project property cancellation");
        }
        finally { dialog.Close(); }
        Console.WriteLine("PROPERTY_DETAILS_OK");
    }
}
