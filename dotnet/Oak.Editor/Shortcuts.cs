using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Oak.Application;

internal static partial class Shortcuts
{
    private static readonly Dictionary<string, Key> Named = new()
    {
        ["-"] = Key.OemMinus, ["="] = Key.OemPlus, [","] = Key.OemComma, ["."] = Key.OemPeriod,
        ["/"] = Key.OemQuestion, ["["] = Key.OemOpenBrackets, ["]"] = Key.OemCloseBrackets,
        ["\\"] = Key.OemBackslash, [";"] = Key.OemSemicolon, ["'"] = Key.OemQuotes,
        ["`"] = Key.OemTilde, ["backspace"] = Key.Back, ["space"] = Key.Space,
        ["left"] = Key.Left, ["up"] = Key.Up, ["down"] = Key.Down, ["right"] = Key.Right,
        ["home"] = Key.Home, ["end"] = Key.End, ["delete"] = Key.Delete, ["insert"] = Key.Insert,
        ["pageup"] = Key.PageUp, ["pagedown"] = Key.PageDown, ["enter"] = Key.Enter, ["tab"] = Key.Tab,
        ["numpad0"] = Key.NumPad0, ["numpad1"] = Key.NumPad1, ["numpad2"] = Key.NumPad2,
        ["numpad3"] = Key.NumPad3, ["numpad4"] = Key.NumPad4, ["numpad5"] = Key.NumPad5,
        ["numpad6"] = Key.NumPad6, ["numpad7"] = Key.NumPad7, ["numpad8"] = Key.NumPad8,
        ["numpad9"] = Key.NumPad9
    };

    // Limit the accepted vocabulary so numeric enum values and malformed
    // imported strings cannot turn into unrelated Avalonia input events.
    /// <summary>Parse a persisted shortcut into a platform gesture.</summary>
    internal static KeyGesture? Parse(string text)
    {
        string key = text.Trim().ToLowerInvariant();
        var mods = KeyModifiers.None;
        while (key.IndexOf('-') is > 0 and var split)
        {
            var mod = key[..split] switch
            {
                "secondary" or "ctrl" => KeyModifiers.Control,
                "alt" => KeyModifiers.Alt,
                "shift" => KeyModifiers.Shift,
                "cmd" or "super" or "win" => KeyModifiers.Meta,
                _ => KeyModifiers.None
            };
            if (mod == KeyModifiers.None || (mods & mod) != 0) return null;
            mods |= mod;
            key = key[(split + 1)..];
        }
        if (!Named.TryGetValue(key, out var code))
        {
            if (key is [>= 'a' and <= 'z']) code = Key.A + (key[0] - 'a');
            else if (key is [>= '0' and <= '9']) code = Key.D0 + (key[0] - '0');
            else if (key.StartsWith('f') && int.TryParse(key.AsSpan(1), out int n) && n is >= 1 and <= 24)
                code = Key.F1 + (n - 1);
            else return null;
        }
        return new(code, mods);
    }

    /// <summary>Serialize a gesture for shortcut storage.</summary>
    internal static string? Format(Key key, KeyModifiers mods)
    {
        string? name = Named.FirstOrDefault(p => p.Value == key).Key ?? key switch
        {
            >= Key.A and <= Key.Z => key.ToString().ToLowerInvariant(),
            >= Key.D0 and <= Key.D9 => (key - Key.D0).ToString(),
            >= Key.F1 and <= Key.F24 => key.ToString().ToLowerInvariant(),
            _ => null
        };
        if (name == null) return null;
        return (mods.HasFlag(KeyModifiers.Control) ? "secondary-" : "") +
            (mods.HasFlag(KeyModifiers.Meta) ? "cmd-" : "") +
            (mods.HasFlag(KeyModifiers.Alt) ? "alt-" : "") +
            (mods.HasFlag(KeyModifiers.Shift) ? "shift-" : "") + name;
    }

    /// <summary>Detect gestures reserved by the editor.</summary>
    internal static bool Reserved(string id, KeyGesture gesture) =>
        gesture.Equals(Parse("ctrl-shift-l")) || (id != "linkunlink" && gesture.Equals(Parse("ctrl-l")));

    /// <summary>Check that an imported gesture is supported.</summary>
    internal static bool Valid(string id, string text) =>
        text.Length == 0 || Parse(text) != null || !Registry.Any(a => a.Id == id);

    /// <summary>Validate the complete binding set before adopting a file.</summary>
    internal static ShortcutFile Load(string path)
    {
        var file = ShortcutFile.Read(path, Valid);
        file.RestoreLegacyCut();
        _ = Build(file);
        return file;
    }

    /// <summary>Build command lookup tables from the supplied bindings.</summary>
    internal static Dictionary<KeyGesture, KeyGesture?> Build(ShortcutFile file)
    {
        // Validate the final mapping rather than individual overrides: a swap
        // is valid, but an imported delete binding must never shadow Save.
        var owners = new Dictionary<KeyGesture, string>();
        foreach (var entry in Registry)
        {
            var custom = file[entry.Id];
            string[] keys = custom != null && Valid(entry.Id, custom) ? [custom] : entry.Keys;
            foreach (var text in keys)
            {
                if (Parse(text) is not { } gesture) continue;
                if (Reserved(entry.Id, gesture)) throw new InvalidDataException($"{gesture} — {Labels.Library}");
                if (!owners.TryAdd(gesture, entry.Id))
                    throw new InvalidDataException($"{gesture} — {owners[gesture]} / {entry.Id}");
            }
        }
        var redirects = new Dictionary<KeyGesture, KeyGesture?>();
        foreach (var action in Registry)
        {
            if (file[action.Id] is not string text || (text.Length != 0 && Parse(text) == null)) continue;
            foreach (var original in action.Keys) redirects[Parse(original)!] = null;
        }
        // Build destinations separately so swapping two bindings works in either file order.
        foreach (var action in Registry)
            if (file[action.Id] is string text && Parse(text) is { } gesture)
                redirects[gesture] = action.Keys.Length == 0 ? null : Parse(action.Keys[0]);
        return redirects;
    }
}

internal sealed partial class Workspace
{
    private static string ShortcutPath => Path.Combine(OakPaths.Current.Config, "shortcuts");
    private ShortcutFile shortcutFile = new();
    private Dictionary<KeyGesture, KeyGesture?> redirects = new();
    private KeyEventArgs? redirected;
    private readonly List<(WeakReference<MenuItem> Item, KeyGesture Default)> menuKeys = [];

    // A Rust command with no default gesture cannot be replayed as a key.
    // Dispatch its actual menu item, including the current enabled state.
    private readonly Dictionary<string, MenuItem> commandItems = [];
    private readonly Dictionary<KeyGesture, string> commandKeys = [];

    /// <summary>Register the menu control and attach its gesture.</summary>
    private MenuItem BindCommand(string id, MenuItem item)
    {
        commandItems[id] = item;
        item.InputGesture = CommandGesture(id);
        return item;
    }

    /// <summary>Look up the gesture for a command.</summary>
    private KeyGesture? CommandGesture(string id)
    {
        if (shortcutFile[id] is { } text) return Shortcuts.Parse(text);
        return id == "openlibrary" ? Shortcuts.Parse(document == null ? "ctrl-l" : "ctrl-shift-l") : null;
    }

    /// <summary>Check the focus scope required by a binding.</summary>
    private bool CommandHasFocus(string id) => id switch
    {
        "nest" or "syncsourcetime" or "syncwaveformspeed" => timeline.IsKeyboardFocusWithin,
        "resetin" or "resetout" => timeline.IsKeyboardFocusWithin || sourceViewer.IsKeyboardFocusWithin ||
            sequenceViewer.IsKeyboardFocusWithin,
        "fullscreenviewer" => sourceViewer.IsKeyboardFocusWithin || sequenceViewer.IsKeyboardFocusWithin,
        _ => true
    };

    /// <summary>Replace active bindings and refresh command displays.</summary>
    private void SetShortcuts(ShortcutFile file)
    {
        redirects = Shortcuts.Build(file);
        shortcutFile = file;
        commandKeys.Clear();
        foreach (var entry in Shortcuts.Registry.Where(a => a.Keys.Length == 0))
        {
            var key = file[entry.Id] is { } text ? Shortcuts.Parse(text) : null;
            if (key != null) commandKeys.Add(key, entry.Id);
            if (commandItems.TryGetValue(entry.Id, out var item)) item.InputGesture = CommandGesture(entry.Id);
        }
        menuKeys.RemoveAll(pair => !pair.Item.TryGetTarget(out _));
        foreach (var (reference, gesture) in menuKeys)
            if (reference.TryGetTarget(out var item)) item.InputGesture = DisplayGesture(gesture);
    }

    /// <summary>Format the current shortcut for display.</summary>
    private KeyGesture? DisplayGesture(KeyGesture gesture)
    {
        if (document == null && gesture.Equals(Shortcuts.Parse("ctrl-l"))) return gesture;
        if (!redirects.ContainsKey(gesture)) return gesture;
        var action = Shortcuts.Registry.FirstOrDefault(a => a.Keys.Any(k => gesture.Equals(Shortcuts.Parse(k))));
        return action != null && shortcutFile[action.Id] is string text ? Shortcuts.Parse(text) : null;
    }

    /// <summary>Attach workspace bindings to the input surface.</summary>
    internal void AttachShortcuts(Window window)
    {
        AttachEyedropperInput(window);
        // Reroute once through the original focused control. Viewer, timeline and
        // detached panel handlers retain their normal focus and enabled checks.
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e != redirected && !picking && !e.Handled && document != null &&
                DisplayGesture(new(Key.P, KeyModifiers.Control | KeyModifiers.Shift)) is { } palette &&
                palette.Key == e.Key && palette.KeyModifiers == e.KeyModifiers &&
                (palette.KeyModifiers != KeyModifiers.None || e.Source is not TextBox))
            {
                e.Handled = true;
                ShowCommands();
                return;
            }
            if (e == redirected || e.Handled || picking || redirects.Count == 0 ||
                e.Source is not Control source ||
                !redirects.TryGetValue(new(e.Key, e.KeyModifiers), out var target)) return;
            // The welcome screen uses Ctrl+L for the library, not clip linking.
            if (document == null && e.Key == Key.L && e.KeyModifiers == KeyModifiers.Control) return;
            if (document == null && target?.Equals(Shortcuts.Parse("ctrl-l")) == true)
            {
                e.Handled = true;
                return;
            }
            commandKeys.TryGetValue(new(e.Key, e.KeyModifiers), out var command);
            if (source is TextBox || window.FocusManager?.GetFocusedElement() is TextBox)
            {
                if (command != null) return;
                // Preserve editing and character input. Only global commands
                // with non-text gestures may be forwarded while typing.
                if (e.Key is not (>= Key.F1 and <= Key.F24) &&
                    (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift ||
                     e.Key is Key.X or Key.C or Key.V or Key.A or Key.Z or Key.Y or Key.K or Key.Left or Key.Right
                        or Key.Home or Key.End or Key.Back or Key.Delete)) return;
                if (target != null && !(target.Key == Key.F12 && target.KeyModifiers == KeyModifiers.None ||
                    target.Key == Key.F10 && target.KeyModifiers == KeyModifiers.Shift ||
                    target.Key == Key.Q && target.KeyModifiers == KeyModifiers.Control ||
                    target.KeyModifiers.HasFlag(KeyModifiers.Control) &&
                    target.Key is Key.S or Key.N or Key.O or Key.M or Key.OemComma)) return;
            }
            e.Handled = true;
            if (command != null)
            {
                if (commandItems.TryGetValue(command, out var item) && item.IsEnabled && CommandHasFocus(command))
                {
                    if (item == exportSubtitleMenu) ShowCommands(exportSubtitleMenu);
                    else item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                return;
            }
            if (target == null) return;
            redirected = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = target.Key, KeyModifiers = target.KeyModifiers };
            try { source.RaiseEvent(redirected); }
            finally { redirected = null; }
        }, RoutingStrategies.Tunnel);
    }
}
