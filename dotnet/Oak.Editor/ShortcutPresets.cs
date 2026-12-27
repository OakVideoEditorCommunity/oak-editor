using Avalonia.Input;
using Oak.Application;

internal static partial class Shortcuts
{
    // Common Premiere Pro differences from Oak's defaults. IDs not listed keep
    // their Oak defaults. Only bind commands with an equivalent in this editor.
    private static readonly (string Id, string Gesture)[] PremiereDifferences =
    [
        ("newfolder", "secondary-b"),
        ("closeproj", "secondary-shift-w"),
        ("syncwaveform", ""),
        ("trackselecttool", "a"),
        ("addtool", ""),
        ("resetin", "secondary-shift-i"),
        ("resetout", "secondary-shift-o"),
        ("removemarker", "secondary-alt-m"),
        ("newproj", "secondary-alt-n"),
        ("newseq", "secondary-n"),
        ("duplicate", "secondary-shift-/"),
        ("deftransition", "secondary-d"),
        ("clearinout", "secondary-shift-x"),
        ("maximizepanel", "shift-`"),
        ("focusproject", "shift-1"),
        ("focussourceviewer", "shift-2"),
        ("focustimeline", "shift-3"),
        ("focusprogramviewer", "shift-4"),
        ("focusinspector", "shift-5"),
        ("focuseffectlibrary", "shift-7")
    ];

    /// <summary>Builds a Premiere preset from Oak defaults plus the common
    /// Premiere differences, preserving commands unknown to this build.</summary>
    internal static ShortcutFile Premiere(ShortcutFile draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var result = new ShortcutFile();
        foreach (var (id, gesture) in draft.Entries)
            if (Registry.All(action => action.Id != id)) result.Set(id, gesture);
        foreach (var (id, gesture) in PremiereDifferences) result.Set(id, gesture);
        _ = Build(result);
        return result;
    }

    // Resolve duplicate claims in file order, then apply all assignments
    // together. A swap is valid, and unrelated alternate keys survive.
    /// <summary>Combine preset bindings with explicit command overrides.</summary>
    internal static ShortcutFile MergeBindings(ShortcutFile draft,
        IEnumerable<KeyValuePair<string, string>> updates, out int skipped)
    {
        var result = ShortcutFile.Parse(draft.ToString());
        var ids = Registry.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var claimed = new HashSet<KeyGesture>();
        var changed = new HashSet<string>();
        skipped = 0;
        foreach (var (id, text) in updates)
        {
            if (!ids.Contains(id) || changed.Contains(id) ||
                (text.Length > 0 && (Parse(text) is not { } key || Reserved(id, key) || !claimed.Add(key))))
            {
                skipped++;
                continue;
            }
            changed.Add(id);
            result.Set(id, text);
        }
        foreach (var action in Registry)
        {
            if (changed.Contains(action.Id)) continue;
            string[] keys = draft[action.Id] is { } custom ? [custom] : action.Keys;
            if (keys.Any(k => Parse(k) is { } g && claimed.Contains(g)))
                result.Set(action.Id, keys.FirstOrDefault(k => Parse(k) is { } g && !claimed.Contains(g)) ?? "");
        }
        _ = Build(result);
        return result;
    }
}
