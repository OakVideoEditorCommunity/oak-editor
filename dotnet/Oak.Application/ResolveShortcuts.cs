using System.Text;

namespace Oak.Application;

/// <summary>Resolve Keyboard Customization text exports use stable command IDs
/// and pipe-separated alternative gestures. Oak stores one override per action.</summary>
public static class ResolveShortcuts
{
    private static readonly Dictionary<string, string> Actions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fileNewProject"]="newproj", ["fileNewTimeline"]="newseq", ["fileNewFolder"]="newfolder",
        ["fileSaveProject"]="saveproj", ["fileSaveProjectAs"]="saveprojas", ["fileImportMedia"]="import",
        ["fileProjectManager"]="projectmanager", ["fileProjectSettings"]="projectproperties",
        ["fileCloseProject"]="closeproj", ["fileImportSubtitle"]="importsubtitles",
        ["editUndo"]="undo", ["editRedo"]="redo", ["editCut"]="cut", ["editCopy"]="copy",
        ["editPaste"]="paste", ["editPasteInsert"]="pasteinsert", ["editDuplicate"]="duplicate",
        ["editBackspace"]="delete", ["editDelete"]="rippledelete", ["editRippleDelete"]="rippledelete",
        ["editSelectAll"]="selectall", ["editDeselectAll"]="deselectall", ["editLink"]="linkunlink",
        ["editSelectClipsSelectAllBefore"]="selectbeforeplayhead", ["editSelectClipsSelectAllAfter"]="selectafterplayhead",
        ["editClipEnabled"]="enabledisable", ["editSnapping"]="snapping", ["editPointer"]="pointertool",
        ["editBlade"]="razortool", ["editBladeRazor"]="split", ["editM2SplitClip"]="split",
        ["editInsertOverwriteActionInsert"]="insert", ["editInsertOverwriteActionOverwrite"]="overwrite",
        ["editNudgeTrimStepNudgeReverse"]="nudgeleft", ["editNudgeTrimStepNudgeForward"]="nudgeright",
        ["editAddVideoTransition"]="deftransition", ["trimRippleStartToPlayhead"]="rippletoin",
        ["trimRippleEndToPlayhead"]="rippletoout", ["markIn"]="setinpoint", ["markOut"]="setoutpoint",
        ["markResetIn"]="resetin", ["markResetOut"]="resetout", ["markResetInOut"]="clearinout",
        ["markMarkerAdd"]="marker", ["markMarkerClear"]="removemarker", ["controlPlayToggle"]="playpause",
        ["controlPlayForward"]="incspeed", ["controlPlayReverse"]="decspeed", ["controlStop"]="pause",
        ["controlStepForward"]="nextframe", ["controlStepReverse"]="prevframe", ["controlLoop"]="loop",
        ["controlPlayAroundToPlayInToOut"]="playintoout", ["controlClipPrev"]="prevcut", ["controlClipNext"]="nextcut",
        ["controlTimelineStart"]="gotostart", ["controlTimelineEnd"]="gotoend",
        ["controlGotoIn"]="gotoin", ["controlGotoOut"]="gotoout", ["viewZoomSubZoomIn"]="zoomin",
        ["viewZoomSubZoomOut"]="zoomout", ["viewZoomSubZoomToFit"]="showall",
        ["viewActiveWindowSelectionTimeline"]="focustimeline", ["viewActiveWindowSelectionInspector"]="focusinspector",
        ["viewActiveWindowSelectionSourceViewer"]="focussourceviewer", ["viewActiveWindowSelectionTimelineViewer"]="focusprogramviewer",
        ["viewActiveWindowSelectionMediaPoolClips"]="focusproject"
    };

    /// <summary>Map numbered multicam shortcuts to Oak angle commands.</summary>
    static ResolveShortcuts()
    {
        for (int i = 1; i <= 9; i++)
        {
            Actions["editMulticamCutToAngle" + i] = "multicamswitch" + i;
            Actions["editMulticamSwitchToAngle" + i] = "multicamswitch" + i + "nosplit";
        }
    }

    /// <summary>Load Resolve bindings and report skipped entries.</summary>
    public static IReadOnlyList<KeyValuePair<string,string>> Read(string path, out int ignored)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 1024 * 1024) throw new InvalidDataException("Shortcut file exceeds 1 MiB");
        using var reader = new StreamReader(file, new UTF8Encoding(false, true));
        return Parse(reader.ReadToEnd(), out ignored);
    }

    /// <summary>Translate recognized Resolve commands while counting unsupported bindings.</summary>
    public static IReadOnlyList<KeyValuePair<string,string>> Parse(string body, out int ignored)
    {
        ignored = 0;
        var updates = new List<KeyValuePair<string,string>>();
        using var reader = new StringReader(body.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } line)
        {
            int sep = line.IndexOf(":=", StringComparison.Ordinal);
            if (sep < 0 || string.IsNullOrWhiteSpace(line[(sep + 2)..])) continue;
            if (!Actions.TryGetValue(line[..sep].Trim(), out var id)) { ignored++; continue; }
            var key = line[(sep + 2)..].Split('|').Select(Gesture).FirstOrDefault(k => k != null);
            if (key == null) ignored++;
            else updates.Add(new(id, key));
        }
        return updates;
    }

    /// <summary>Normalize modifiers and key names to Oak gestures.</summary>
    private static string? Gesture(string value)
    {
        string key = value.Trim().ToLowerInvariant();
        var modifiers = new List<string>();
        while (key.IndexOf('+') is > 0 and var i)
        {
            string? mod = key[..i].Trim() switch
            {
                "ctrl" or "control" => "ctrl", "alt" or "opt" or "option" => "alt",
                "cmd" or "command" or "meta" => "cmd", "shift" => "shift",
                "num" or "numpad" => "numpad", _ => null
            };
            if (mod == null || modifiers.Contains(mod)) return null;
            key = key[(i + 1)..].TrimStart();
            if (mod == "numpad")
            {
                if (key is not [>= '0' and <= '9']) return null;
                key = "numpad" + key;
                break;
            }
            modifiers.Add(mod);
        }
        string? name = key switch
        {
            "del" => "delete", "ins" => "insert", "return" => "enter", "pgup" => "pageup",
            "pgdn" or "pgdown" => "pagedown", "spacebar" => "space", "+" => "=",
            "delete" or "insert" or "home" or "end" or "left" or "right" or "up" or "down" or
            "enter" or "pageup" or "pagedown" or "tab" or "backspace" or "space" => key,
            [>= 'a' and <= 'z' or >= '0' and <= '9'] => key,
            [var c] when "-=,./[]\\;'`".Contains(c) => key,
            _ when key.StartsWith('f') && int.TryParse(key.AsSpan(1), out var n) && n is >= 1 and <= 24 => key,
            _ when key.StartsWith("numpad") && key.Length == 7 && char.IsAsciiDigit(key[6]) => key,
            _ => null
        };
        if (name == null) return null;
        modifiers.Add(name);
        return string.Join('-', modifiers);
    }
}
