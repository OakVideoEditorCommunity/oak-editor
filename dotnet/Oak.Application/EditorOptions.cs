namespace Oak.Application;

public enum OpenFxStartup { Automatic, Required, Disabled }

public sealed record EditorOptions(string? ReadManifest, string[] Remaining, bool AllowEdits = false,
    bool SdrPreview = false, OpenFxStartup OpenFx = OpenFxStartup.Automatic, bool UseOpenFxWorker = false)
{
    public static EditorOptions Parse(string[] args)
    {
        string? manifest = null;
        bool edits = false, sdr = false, noOpenFx = false, worker = false;
        var remaining = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--sdr-preview")
            {
                sdr = true;
                continue;
            }
            if (args[i] == "--ofx-worker")
            {
                worker = true;
                continue;
            }
            if (args[i] is "--no-ofx" or "--safe-mode")
            {
                noOpenFx = true;
                continue;
            }
            if (args[i] is not ("--opp-read" or "--opp-edit"))
            {
                remaining.Add(args[i]);
                continue;
            }
            edits = args[i] == "--opp-edit";
            if (manifest != null || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) ||
                args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Expected --opp-read or --opp-edit <plugin.toml> once");
            manifest = Path.GetFullPath(args[i]);
        }
        bool required = remaining.Contains("--ofx") || remaining is ["--smoke", "ofx"];
        if (noOpenFx && (required || worker)) throw new ArgumentException("OpenFX was both required and disabled");
        var openFx = noOpenFx || remaining is ["--smoke", _] && !required ? OpenFxStartup.Disabled
            : required ? OpenFxStartup.Required : OpenFxStartup.Automatic;
        return new(manifest, remaining.ToArray(), edits, sdr, openFx, worker);
    }
}
