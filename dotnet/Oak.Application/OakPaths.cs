namespace Oak.Application;

/// <summary>
/// Oak owns these four roots. Explicitly selected libraries, media and project
/// files stay where the user put them. Quercus owns its own configuration.
/// </summary>
public sealed record OakPaths(string Home, string Config, string Data, string State, string Cache, string Preview)
{
    public static OakPaths Current { get; } = Resolve();
    public string Library => Path.Combine(Data, "library.db");
    public string Logs => OperatingSystem.IsMacOS() ? Path.Combine(Home, "Library", "Logs", "Oak") :
        OperatingSystem.IsWindows() ? Path.Combine(Data, "Logs") : Path.Combine(State, "logs");

    /// <summary>Derive platform roots for the current user.</summary>
    private static OakPaths Resolve()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(home)) throw new IOException("No home directory");
        string preview = Path.Combine(local, "oak-nativeaot");
        if (OperatingSystem.IsWindows())
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            string data = Path.Combine(local, "Oak");
            return new(home, Path.Combine(roaming, "Oak"), data, Path.Combine(data, "State"),
                Path.Combine(data, "Cache"), preview);
        }
        if (OperatingSystem.IsMacOS())
        {
            string data = Path.Combine(home, "Library", "Application Support", "Oak");
            return new(home, Path.Combine(data, "Config"), data, Path.Combine(data, "State"),
                Path.Combine(home, "Library", "Caches", "Oak"), preview);
        }
        return Unix(home, Environment.GetEnvironmentVariable);
    }

    /// <summary>XDG requires absolute paths. Empty and relative overrides take the standard default.</summary>
    public static OakPaths Unix(string home, Func<string, string?> env)
    {
        // Ignore relative XDG paths so storage is independent of the working directory.
        string Root(string key, string fallback)
        {
            var path = env("XDG_" + key + "_HOME");
            return Path.IsPathFullyQualified(path ?? "") ? path! : Path.Combine(home, fallback);
        }
        var data = Root("DATA", Path.Combine(".local", "share"));
        return new(home, Path.Combine(Root("CONFIG", ".config"), "oak"),
            Path.Combine(data, "oak"), Path.Combine(Root("STATE", Path.Combine(".local", "state")), "oak"),
            Path.Combine(Root("CACHE", ".cache"), "oak"), Path.Combine(data, "oak-nativeaot"));
    }

    /// <summary>
    /// Import legacy trees only during the two transition releases. Originals
    /// remain backups. Publish each copy atomically, keep existing destinations,
    /// and retry failed migrations on next startup. Never traverse symlinks.
    /// </summary>
    private static Version Release => typeof(OakPaths).Assembly.GetName().Version!;
    /// <summary>Limit automatic imports to migration releases.</summary>
    private static bool Transition(Version version) => version.Major == 0 && version.Minor is 6 or 7;

    public string? PriorLibrary => Transition(Release) &&
        File.Exists(Path.Combine(Config, "library.db")) && Config != Data
        ? Path.Combine(Config, "library.db") : null;

    // Resolve only known former defaults. A user-selected database with the
    // same basename elsewhere must remain independent of the migrated copy.
    /// <summary>Reconcile remembered library paths with migration policy.</summary>
    public string ResolveRemembered(string path, Version? version = null)
    {
        // Both libraries may have been edited independently since migration.
        // A picker selection of an existing database always wins on restart.
        if (File.Exists(path) || !Transition(version ?? Release) || path.Contains('\0') || !Path.IsPathFullyQualified(path) || !File.Exists(Library))
            return path;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var root in new[] { Config, Preview, Path.Combine(Home, ".oak"), Path.Combine(Home, ".config", "oak") })
            if (Path.GetFullPath(path).Equals(Path.Combine(root, "library.db"), comparison)) return Library;
        return path;
    }

    /// <summary>Apply migration rules for the running editor version.</summary>
    public IReadOnlyList<string> Migrate() => Migrate(Release);

    /// <summary>Copy eligible legacy state while retaining originals and collecting individual
    /// failures.</summary>
    public IReadOnlyList<string> Migrate(Version version)
    {
        var errors = new List<string>();
        if (!Transition(version)) return errors;
        string marker = Path.Combine(State, $"imported-v0.{version.Minor}");
        // Exists() also returns false for permission errors. Only absence is
        // a successful no-op, so inaccessible sources must reach Attempt.
        // Distinguish missing paths from entries with attributes.
        static FileAttributes? Attributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }
        // Detect links before descending into legacy directories.
        static bool Linked(string path) => Attributes(path)?.HasFlag(FileAttributes.ReparsePoint) == true;
        // Record one failure and continue with unrelated imports.
        void Attempt(string source, Action run)
        {
            try { run(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException)
            { errors.Add($"{source} ({ex.Message})"); }
        }
        bool complete = false;
        Attempt(marker, () =>
        {
            if (Linked(State) || Linked(marker)) throw new IOException("Linked migration state");
            complete = Attributes(marker) != null;
            if (complete) return;
            foreach (string root in new[] { Config, Data, Cache })
                if (Linked(root)) throw new IOException($"Linked migration directory {root}");
        });
        if (complete || errors.Count != 0) return errors;
        string? copiedLibrary = null;
        // Preserve an existing destination when importing an entry.
        void Import(string source, string target)
        {
            Attempt(source, () =>
            {
                if (Attributes(source) is not { } attributes || attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                if (Path.GetFullPath(source) == Path.GetFullPath(target)) return;
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    if (Path.GetRelativePath(source, target).Split(Path.DirectorySeparatorChar)[0] != ".." &&
                        Path.GetPathRoot(source) == Path.GetPathRoot(target))
                        throw new IOException("Destination inside legacy tree");
                    if (Linked(target))
                        throw new IOException("Linked migration destination");
                    foreach (var entry in Directory.EnumerateFileSystemEntries(source))
                        Import(entry, Path.Combine(target, Path.GetFileName(entry)));
                    return;
                }
                if (Attributes(target) != null) return;
                string name = Path.GetFileName(source);
                if (name.EndsWith("-wal") || name.EndsWith("-shm") || name.EndsWith("-journal"))
                {
                    if (File.Exists(source[..source.LastIndexOf('-')])) return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string temp = target + "." + Guid.NewGuid().ToString("N");
                try
                {
                    if (name == "library.db" || File.Exists(source + "-wal"))
                        LibrarySnapshot.Backup(source, temp, default, null);
                    else File.Copy(source, temp, false);
                    File.Move(temp, target, false);
                    if (target == Library) copiedLibrary = Path.GetFullPath(source);
                }
                finally { File.Delete(temp); }
            });
        }
        // Traverse the source tree without following linked directories.
        void Tree(string root)
        {
            Attempt(root, () =>
            {
                if (Attributes(root) is not { } flags || flags.HasFlag(FileAttributes.ReparsePoint)) return;
                foreach (string entry in Directory.EnumerateFileSystemEntries(root))
                {
                    string name = Path.GetFileName(entry);
                    var dest = name switch
                    {
                        "config" => Config, "cache" => Cache, "data" => Data, "state" => State,
                        "config.toml" or "shortcuts" or "preferences.json" => Path.Combine(Config, name),
                        "recovery" or "last-library" or "logs" => Path.Combine(State, name),
                        "mediacache" or "proxy" => Path.Combine(Cache, name),
                        _ => Path.Combine(Data, name)
                    };
                    Import(entry, dest);
                }
            });
        }
        Import(Path.Combine(Config, "library.db"), Library);
        Import(Path.Combine(Config, "mediacache"), Path.Combine(Cache, "mediacache"));
        string priorCache = Path.Combine(Path.GetDirectoryName(Preview)!, "cache");
        Attempt(priorCache, () =>
        {
            if (!Linked(priorCache)) Import(Path.Combine(priorCache, "oak-nativeaot"), Cache);
        });
        Tree(Preview);
        Import(Path.Combine(Path.GetDirectoryName(Cache)!, "oak-nativeaot"), Cache);
        string oldConfig = Path.Combine(Home, ".config", "oak");
        if (oldConfig != Config) Tree(oldConfig);
        Tree(Path.Combine(Home, ".oak"));
        // Preview state can be enumerated before its library. Persist the
        // final location now so 0.8 never needs to recognize legacy paths.
        string remembered = Path.Combine(State, "last-library");
        if (errors.Count == 0) Attempt(remembered, () =>
        {
            if (Attributes(remembered) == null || Linked(remembered) || Linked(Library)) return;
            string old = File.ReadAllText(remembered);
            // Redirect an existing source only when this migration copied
            // that exact library into a previously vacant destination.
            string updated = copiedLibrary != null && Path.IsPathFullyQualified(old) &&
                !old.Contains('\0') && Path.GetFullPath(old) == copiedLibrary
                ? Library : ResolveRemembered(old, version);
            if (old == updated) return;
            string temp = remembered + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, updated);
                File.Move(temp, remembered, true);
            }
            finally { File.Delete(temp); }
        });
        if (errors.Count == 0) Attempt(marker, () =>
        {
            Directory.CreateDirectory(State);
            using var created = new FileStream(marker, FileMode.CreateNew, FileAccess.Write);
        });
        return errors;
    }
}
