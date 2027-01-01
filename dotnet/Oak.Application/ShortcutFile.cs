using System.Text;

namespace Oak.Application;

/// <summary>Rust's shortcuts file uses a stable action ID, a tab and a GPUI
/// keystroke. Empty values explicitly unbind. Keep unknown actions on edit.</summary>
public sealed class ShortcutFile
{
    private const string Header = "# Oak shortcuts v1";
    public bool HasHeader { get; private set; }
    private readonly Dictionary<string, string> bindings = new(StringComparer.Ordinal);
    public string? this[string id] => bindings.GetValueOrDefault(id);
    public IEnumerable<KeyValuePair<string, string>> Entries => bindings;

    /// <summary>Replace a command binding or explicitly unbind it.</summary>
    public void Set(string id, string? gesture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.IndexOfAny(['\t', '\r', '\n']) >= 0 || gesture?.IndexOfAny(['\t', '\r', '\n']) >= 0)
            throw new ArgumentException("Expected one shortcut");
        if (gesture == null) bindings.Remove(id);
        else bindings[id] = gesture.Trim();
    }

    // The old unversioned profile accidentally assigned Cut's key to New Project.
    // Limit migration to that pair so an explicit unbind or import still works.
    public void RestoreLegacyCut()
    {
        if (HasHeader || this["cut"] != "" ||
            !string.Equals(this["newproj"], "ctrl-x", StringComparison.OrdinalIgnoreCase)) return;
        Set("newproj", null);
        Set("cut", null);
    }

    /// <summary>Parse shortcut pairs using optional caller validation.</summary>
    public static ShortcutFile Parse(string body, Func<string, string, bool>? valid = null)
    {
        var file = new ShortcutFile();
        using var reader = new StringReader(body);
        while (reader.ReadLine() is { } line)
        {
            if (line == Header) { file.HasHeader = true; continue; }
            int tab = line.IndexOf('\t');
            if (tab <= 0 || line.IndexOf('\t', tab + 1) >= 0) continue;
            string id = line[..tab].Trim();
            string value = line[(tab + 1)..].Trim();
            if (id.Length > 0 && (valid == null || valid(id, value))) file.Set(id, value);
        }
        return file;
    }

    /// <summary>Apply the import parser to a saved file.</summary>
    public static ShortcutFile Read(string path, Func<string, string, bool>? valid = null)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024) throw new InvalidDataException("Shortcut file exceeds 1 MiB");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return Parse(reader.ReadToEnd(), valid);
    }

    /// <summary>Serialize one binding per line.</summary>
    public override string ToString() => string.Join("\n", bindings.Select(pair => $"{pair.Key}\t{pair.Value}"));

    /// <summary>Honor the caller’s overwrite and export policies.</summary>
    public void Save(string path, bool overwrite, bool export = false)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, $".shortcuts-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(temp, export ? Header + "\n" + ToString() : ToString());
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }
}
