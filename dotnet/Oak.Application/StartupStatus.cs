namespace Oak.Application;

/// <summary>The editor sends only fixed markers. A closed pipe after arming
/// means the process died before its first workspace became usable.</summary>
public static class StartupStatus
{
    /// <summary>Detect an unfinished launch from the startup marker.</summary>
    public static bool Interrupted(TextReader input)
    {
        if (input.ReadLine() != "starting") return false;
        return input.ReadLine() != "ready";
    }

    /// <summary>Exclude helper and diagnostic runs from normal startup monitoring.</summary>
    public static bool Monitor(string[] args) =>
        !args.Any(a => a is "--no-ofx" or "--safe-mode" or "--smoke" or "--library-add"
            or "--sqlite-location" or "--probe-ofx" or "--startup-monitor");
}
