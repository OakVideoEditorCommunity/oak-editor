using Avalonia.Controls;
using Avalonia.Interactivity;

internal sealed partial class Workspace
{
    private const string LanguageMenuHeader = "Language";

    private static string LanguageRestartNotice => Labels.Translate(
        "preferences.language.restart",
        "Language changed. Restart Oak to apply the new language.");

    /// <summary>Build the language submenu using native language names.</summary>
    private MenuItem BuildLanguageMenu()
    {
        var packs = Labels.Packs;
        string[] codes = new[] { "" }.Concat(packs.Codes).ToArray();
        var root = new MenuItem { Header = LanguageMenuHeader };
        var items = new List<MenuItem>();
        // Mark the currently selected language.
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

    /// <summary>Persist the new language and present the restart notice.</summary>
    private void SelectLanguage(string code)
    {
        var next = preferences with { Language = code };
        if (!App.Smoke) next.Save(SettingsFile);
        preferences = App.Defaults = next;
        status.Text = LanguageRestartNotice;
    }

    /// <summary>Exercise language selection and menu state.</summary>
    internal void VerifyLanguageMenu()
    {
        var packs = Labels.Packs;
        string[] expected = new[] { "" }.Concat(packs.Codes).ToArray();

        // Check a language entry against the expected selection.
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
                !string.Equals(entry.Tag as string, original.Language, StringComparison.OrdinalIgnoreCase));
            if (alternate >= 0)
            {
                string target = expected[alternate];
                entries[alternate].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (!string.Equals(preferences.Language, target, StringComparison.Ordinal))
                    throw new Exception("Language selection did not update preferences");
                if (!ReferenceEquals(App.Defaults, preferences) || App.Defaults.Language != target)
                    throw new Exception("Language selection did not update defaults");
                if (status.Text != LanguageRestartNotice)
                    throw new Exception("Language restart notice missing");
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
