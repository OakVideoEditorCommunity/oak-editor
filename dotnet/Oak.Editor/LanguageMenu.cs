using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Interactivity;

internal sealed partial class Workspace
{
    private const string LanguageMenuHeader = "Language";

    private void ShowLanguageRestart(string code)
    {
        string T(string key, string fallback) => Labels.Packs.GetFor(code, key, fallback);
        var notice = T("preferences.language.restart", "Language changed. Restart Oak to apply the new language.");
        status.Text = notice;
        var ok = new Button
        {
            Content = T("dialog.ok", "OK"), IsDefault = true, IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = T("preferences.language", "Language"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 400, SizeToContent = SizeToContent.Height, CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 18,
                Children = { new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap }, ok }
            }
        };
        ok.Click += (_, _) => dialog.Close();
        _ = dialog.ShowDialog(this);
    }

    private MenuItem BuildLanguageMenu()
    {
        var packs = Labels.Packs;
        string[] codes = new[] { "" }.Concat(packs.Codes).ToArray();
        var root = new MenuItem { Header = LanguageMenuHeader };
        var items = new List<MenuItem>();
        void Refresh()
        {
            foreach (var item in items)
                item.IsChecked = string.Equals(item.Tag as string, preferences.Language,
                    StringComparison.OrdinalIgnoreCase);
        }
        foreach (string value in codes)
        {
            string code = value;
            string label = code.Length == 0
                ? Labels.Translate("ui.LanguageMenu.system_default", "System default")
                : packs.Name(code);
            var item = Item(label, () =>
            {
                try { SelectLanguage(code); } finally { Refresh(); }
            });
            item.Tag = code;
            item.ToggleType = MenuItemToggleType.CheckBox;
            items.Add(item);
            root.Items.Add(item);
        }
        Refresh();
        root.SubmenuOpened += (_, _) => Refresh();
        return root;
    }

    private void SelectLanguage(string code)
    {
        if (string.Equals(code, preferences.Language, StringComparison.OrdinalIgnoreCase)) return;
        var next = preferences with { Language = code };
        if (!App.Smoke) next.Save(SettingsFile);
        preferences = App.Defaults = next;
        ShowLanguageRestart(code);
    }

    internal void VerifyLanguageMenu()
    {
        var packs = Labels.Packs;
        string[] expected = new[] { "" }.Concat(packs.Codes).ToArray();

        void Check(MenuItem root, string where)
        {
            if (!Equals(root.Header, LanguageMenuHeader))
                throw new Exception($"{where} language menu header");
            var entries = root.Items.OfType<MenuItem>().ToArray();
            if (entries.Length != expected.Length || root.Items.Count != expected.Length)
                throw new Exception($"{where} language entry count");
            for (int i = 0; i < expected.Length; i++)
            {
                string code = expected[i];
                string label = code.Length == 0
                    ? Labels.Translate("ui.LanguageMenu.system_default", "System default")
                    : packs.Name(code);
                if (!Equals(entries[i].Header, label) || !Equals(entries[i].Tag, code))
                    throw new Exception($"{where} language entry {code}");
                bool selected = string.Equals(code, preferences.Language, StringComparison.OrdinalIgnoreCase);
                if (entries[i].ToggleType != MenuItemToggleType.CheckBox ||
                    (entries[i].IsChecked == true) != selected)
                    throw new Exception($"{where} checked state {code}");
            }
            if (entries.Count(entry => entry.IsChecked == true) > 1)
                throw new Exception($"{where} multiple checked languages");
        }

        var top = menu.Items.OfType<MenuItem>()
            .Where(item => Equals(item.Header, LanguageMenuHeader)).ToArray();
        if (top.Length != 1)
            throw new Exception("Project manager language menu missing or duplicated");
        if (menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, Labels.ViewMenu)))
            throw new Exception("Project manager unexpectedly has a View menu");
        Check(top[0], "Project manager");
        Check(BuildLanguageMenu(), "View");

        var original = preferences;
        string originalStatus = status.Text ?? "";
        try
        {
            var entries = top[0].Items.OfType<MenuItem>().ToArray();
            int alternate = Array.FindIndex(entries, entry =>
                entry.Tag as string == (packs.Active == "zh-CN" ? "en-US" : "zh-CN"));
            if (alternate >= 0)
            {
                string target = expected[alternate];
                entries[alternate].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (!string.Equals(preferences.Language, target, StringComparison.Ordinal))
                    throw new Exception("Language selection did not update preferences");
                if (!ReferenceEquals(App.Defaults, preferences) || App.Defaults.Language != target)
                    throw new Exception("Language selection did not update defaults");
                var dialog = OwnedWindows.Single();
                var targetPack = new Oak.Application.LanguagePacks([], target);
                if (dialog.Title != targetPack.Get("preferences.language", "Language") ||
                    dialog.Content is not StackPanel body || body.Children[0] is not TextBlock text ||
                    text.Text != targetPack.Get("preferences.language.restart", "") ||
                    status.Text != text.Text || packs.Active == target)
                    throw new Exception("Language restart dialog did not use the selected language");
                dialog.Close();
                entries[alternate].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (OwnedWindows.Count != 0) throw new Exception("Unchanged language prompted for restart");
                Check(top[0], "Project manager after selection");
                if (entries.Count(entry => entry.IsChecked == true) != 1)
                    throw new Exception("Language selection did not keep one checked item");
                if (menu.Items.OfType<MenuItem>().Count(item => Equals(item.Header, LanguageMenuHeader)) != 1)
                    throw new Exception("Language menu duplicated after selection");
            }
        }
        finally
        {
            preferences = App.Defaults = original;
            status.Text = originalStatus;
            UpdateMenu();
        }
        Check(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, LanguageMenuHeader)), "Restored");
        Console.WriteLine("LANGUAGE_MENU_OK");
    }
}
