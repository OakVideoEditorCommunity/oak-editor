using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Oak.Application;

internal sealed partial class Workspace
{
    internal const string AboutWebsiteUrl = "https://www.oakvideoeditor.org";
    internal const string AboutSourceUrl = "https://github.com/OakVideoEditorCommunity/oak-editor";
    // The bug-report and feedback entries share one public form.
    internal const string AboutBugReportUrl = "https://www.oakvideoeditor.org/bug-report";
    internal const string AboutFeedbackUrl = AboutBugReportUrl;
    internal const string AboutLicenseUrl = "https://www.gnu.org/licenses/gpl-3.0.html";

    internal static string AboutVersionText => "Oak Video Editor " + UpdateCheck.Current;

    /// <summary>Build a named external link for the about panel.</summary>
    private static Button AboutLink(string label, string url)
    {
        var link = new Button
        {
            Content = label,
            Tag = url,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(5, 2),
            Foreground = Panels.Icon,
            Cursor = new Cursor(StandardCursorType.Hand),
            Margin = new Thickness(0, 0, 4, 4)
        };
        AutomationProperties.SetName(link, label);
        ToolTip.SetTip(link, url);
        link.Click += (_, _) => OpenWeb(url);
        return link;
    }

    /// <summary>Show product information owned by the current editor window.</summary>
    internal Window ShowAboutDialog()
    {
        string title = Labels.Translate("about.title", "About Oak");
        var version = new SelectableTextBlock
        {
            Name = "about-version",
            Tag = "about-version",
            Text = AboutVersionText,
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = Panels.Text,
            TextWrapping = TextWrapping.Wrap
        };
        var description = new SelectableTextBlock
        {
            Name = "about-description",
            Tag = "about-description",
            Text = Labels.Translate("about.description",
                "Oak Video Editor is a free open source non-linear video editor. This software is licensed under the GNU GPL Version 3."),
            Foreground = Panels.Text,
            TextWrapping = TextWrapping.Wrap
        };
        var thanks = new SelectableTextBlock
        {
            Name = "about-thanks",
            Tag = "about-thanks",
            Text = Labels.Translate("about.thanks",
                "Special thanks to Enzo GD, our Community Promoter, for his generous support in spreading the word about this project in its early days."),
            Foreground = Panels.Text,
            TextWrapping = TextWrapping.Wrap
        };
        var forkNotice = new SelectableTextBlock
        {
            Name = "about-fork-notice",
            Tag = "about-fork-notice",
            Text = Labels.Translate("about.fork_notice", "This project is a fork of Olive Video Editor."),
            Foreground = Panels.Muted,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        var links = new WrapPanel
        {
            Name = "about-links",
            Tag = "about-links",
            Children =
            {
                AboutLink(Labels.Translate("menu.help.bug_report", "Report a Bug…"), AboutBugReportUrl),
                AboutLink(Labels.Translate("menu.help.feedback", "Send Feedback…"), AboutFeedbackUrl),
                AboutLink(Labels.Translate("update.download", "Go to Downloads"), UpdateCheck.Downloads),
                AboutLink(AboutWebsiteUrl, AboutWebsiteUrl),
                AboutLink(AboutSourceUrl, AboutSourceUrl),
                AboutLink(AboutLicenseUrl, AboutLicenseUrl)
            }
        };
        var close = new Button
        {
            Content = Labels.Translate("dialog.close", "Close"),
            IsDefault = true,
            IsCancel = true,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { close }
        };
        var dialog = new Oak.Views.AboutView { DataContext = new Oak.Views.DialogHeading(title), Background = Panels.Surface };
        dialog.Fields.Children.Insert(0, version);
        dialog.Fields.Children.Insert(1, description);
        dialog.Fields.Children.Insert(2, thanks);
        dialog.Fields.Children.Insert(3, forkNotice);
        dialog.Fields.Children.Insert(4, new Border { Height = 1, Background = Panels.Control, Opacity = .7 });
        dialog.Fields.Children.Insert(5, links);
        dialog.Fields.Children.Insert(6, footer);
        close.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => close.Focus();
        _ = dialog.ShowDialog(this);
        return dialog;
    }

    /// <summary>Expose the about action to the workspace menu.</summary>
    private void ShowAbout() => _ = ShowAboutDialog();

    // Opens the real dialog and verifies its copy, live version and links
    // without launching a browser or accessing the network.
    /// <summary>Check that the about dialog presents the expected localized content.</summary>
    internal void VerifyAbout()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        string title = Labels.Translate("about.title", "About Oak");
        var dialog = ShowAboutDialog();
        dialog.UpdateLayout();
        try
        {
            if (dialog.Title != title) throw new Exception("About dialog title");
            if (!OwnedWindows.Contains(dialog)) throw new Exception("About dialog is not modal");
            // Collect the displayed text for the about-dialog check.
            string Text(string id)
            {
                var block = dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => Equals(t.Tag, id));
                return block.Text ?? "";
            }
            if (Text("about-version") != AboutVersionText ||
                !AboutVersionText.StartsWith("Oak Video Editor " + UpdateCheck.Current, StringComparison.Ordinal))
                throw new Exception("About dialog version");
            if (Text("about-description") != Labels.Translate("about.description",
                    "Oak Video Editor is a free open source non-linear video editor. This software is licensed under the GNU GPL Version 3."))
                throw new Exception("About dialog description");
            if (Text("about-thanks") != Labels.Translate("about.thanks",
                    "Special thanks to Enzo GD, our Community Promoter, for his generous support in spreading the word about this project in its early days."))
                throw new Exception("About dialog thanks");
            if (Text("about-fork-notice") != Labels.Translate("about.fork_notice",
                    "This project is a fork of Olive Video Editor."))
                throw new Exception("About dialog fork notice");
            (string Label, string Url)[] expectedLinks =
            [
                (Labels.Translate("menu.help.bug_report", "Report a Bug…"), "https://www.oakvideoeditor.org/bug-report"),
                (Labels.Translate("menu.help.feedback", "Send Feedback…"), "https://www.oakvideoeditor.org/bug-report"),
                (Labels.Translate("update.download", "Go to Downloads"), UpdateCheck.Downloads),
                (AboutWebsiteUrl, AboutWebsiteUrl),
                (AboutSourceUrl, AboutSourceUrl),
                (AboutLicenseUrl, AboutLicenseUrl)
            ];
            var links = dialog.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Tag is string url && url.StartsWith("https://", StringComparison.Ordinal)).ToArray();
            if (links.Length != expectedLinks.Length ||
                expectedLinks.Any(expected => !links.Any(link =>
                    Equals(link.Tag, expected.Url) && Equals(link.Content, expected.Label))))
                throw new Exception("About dialog links");
            var close = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel);
            if (!Equals(close.Content, Labels.Translate("dialog.close", "Close")))
                throw new Exception("About dialog close button");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialog.IsVisible) throw new Exception("About dialog did not close");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
        }
        var update = ShowRelease(new ReleaseNotice("v99.0.0", "Test release"));
        try
        {
            update.UpdateLayout();
            if (!update.IsVisible || !update.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                block.Text?.Contains("v99.0.0") == true && block.Text.Contains(UpdateCheck.Current)))
                throw new Exception("Update dialog versions");
            var skip = update.GetVisualDescendants().OfType<Button>().Single(button =>
                Equals(button.Content, Labels.Translate("update.skip", "skip")));
            skip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (update.IsVisible || preferences.SkippedUpdate != "v99.0.0" ||
                UpdateCheck.ShouldNotify(preferences, "99.0.0"))
                throw new Exception("Skip this version");
        }
        finally { if (update.IsVisible) update.Close(); }
        Console.WriteLine("ABOUT_OK");
    }
}
