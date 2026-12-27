namespace Quercus;

public sealed unsafe partial class EditorSession
{
    // Run in an isolated helper. Importing Rust's persistent configuration into
    // the interactive process could enable write-through on working copies.
    /// <summary>Resolve the configured project library and separately indicate default selection.</summary>
    public static string? ConfiguredLibrary(out bool useDefault)
    {
        useDefault = false;
        if (Native.core_config_load() == 0) throw new IOException("Cannot load library configuration");
        // Read a UTF-8 configuration value from the storage section.
        static string Read(string name)
        {
            var bytes = Utf8.GetBytes(name);
            // Pin the key and section only for the native configuration lookup.
            int Config(byte* buffer, nuint size)
            {
                fixed (byte* key = bytes, group = "Storage"u8)
                    return Native.core_config_get(group, 7, key, (nuint)bytes.Length, buffer, size);
            }
            return Config(null, 0) > 0 ? GraphText(Config).Trim() : "";
        }
        const string scheme = "quercusdb+sqlite://";
        var uri = Read("LibraryUri");
        if (uri.Length > 0)
            return uri.StartsWith(scheme, StringComparison.Ordinal) ? uri[scheme.Length..] : null;
        if (Read("Backend") == "pg") return null;
        var path = Read("SqlitePath");
        if (path.Length > 0) return path;
        useDefault = true;
        var directory = GraphText(Native.core_file_get_configuration_location);
        return Path.IsPathFullyQualified(directory) ? Path.Combine(directory, "library.db") : null;
    }
}
