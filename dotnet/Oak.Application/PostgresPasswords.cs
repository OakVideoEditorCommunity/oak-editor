using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Oak.Application;

/// <summary>Passwords stay in the desktop credential store. No cleartext file fallback.</summary>
public static class PostgresPasswords
{
    private const string Service = "org.oakvideoeditor.Oak.PostgreSQL";

    // Keep each TLS policy separate so a saved password cannot silently follow a downgrade.
    /// <summary>Derive the secret lookup key from the database address.</summary>
    internal static string Key(string address)
    {
        PostgresLibrary.ValidateBookmark(address);
        var uri = new Uri(PostgresLibrary.Parse(address).EngineUri);
        if (uri.UserInfo.Length == 0) throw new ArgumentException("Username required");
        return uri.UserInfo + "@" + uri.Authority + uri.AbsolutePath + uri.Query;
    }

    /// <summary>Retrieve the database password off the UI thread.</summary>
    public static Task<string?> Read(string address) => Task.Run(() => Access(Key(address), null));
    // An empty value deletes a previously saved password.
    /// <summary>Store a database password independently of its bookmark.</summary>
    public static Task Save(string address, string password) => Task.Run(() => Access(Key(address), password));

    // Service logins are bound to the management service address and username
    // only, never to the library address the service returns.
    /// <summary>Scope service credentials to the server and user.</summary>
    internal static string ServiceKey(string service, string username)
    {
        if (string.IsNullOrEmpty(username) || username.Any(char.IsControl))
            throw new ArgumentException("Username required", nameof(username));
        return RemoteLibraryService.NormalizeAddress(service) + "\n" + username;
    }

    /// <summary>Read the WebAdmin password separately from database credentials.</summary>
    public static Task<string?> ReadService(string service, string username) =>
        Task.Run(() => Access(ServiceKey(service, username), null));

    // An empty value deletes a previously saved password.
    /// <summary>Update the control-plane login only.</summary>
    public static Task SaveService(string service, string username, string password) =>
        Task.Run(() => Access(ServiceKey(service, username), password));

    /// <summary>Select the platform’s credential store for this operation.</summary>
    private static string? Access(string key, string? value)
    {
        if (OperatingSystem.IsMacOS()) return Keychain(key, value);
        if (OperatingSystem.IsWindows()) return Windows(key, value);
        var info = new ProcessStartInfo("/usr/bin/secret-tool")
        {
            UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add(value switch { null => "lookup", "" => "clear", _ => "store" });
        if (!string.IsNullOrEmpty(value)) info.ArgumentList.Add("--label=Oak PostgreSQL");
        foreach (var arg in new[] { "application", Service, "account", key }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (value != null) process.StandardInput.Write(value);
        process.StandardInput.Close();
        if (!process.WaitForExit(30000))
        {
            process.Kill();
            throw new IOException();
        }
        if (process.ExitCode != 0)
        {
            if (value == null && process.ExitCode == 1 && errors.Result.Length == 0) return null;
            throw new IOException();
        }
        return value == null ? output.Result : null;
    }

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    /// <summary>Obtain Keychain-owned bytes and their item reference.</summary>
    [DllImport(Security)] private static extern unsafe int SecKeychainFindGenericPassword(nint chain, uint sl, byte* service, uint al, byte* account, out uint length, out nint data, out nint item);
    /// <summary>Create a password entry for a new identity.</summary>
    [DllImport(Security)] private static extern unsafe int SecKeychainAddGenericPassword(nint chain, uint sl, byte* service, uint al, byte* account, uint length, byte* data, nint item);
    /// <summary>Replace password bytes on an existing item.</summary>
    [DllImport(Security)] private static extern unsafe int SecKeychainItemModifyAttributesAndData(nint item, nint attrs, uint length, byte* data);
    /// <summary>Remove the selected Keychain entry.</summary>
    [DllImport(Security)] private static extern int SecKeychainItemDelete(nint item);
    /// <summary>Return password storage allocated by the Keychain lookup.</summary>
    [DllImport(Security)] private static extern int SecKeychainItemFreeContent(nint attrs, nint data);
    /// <summary>Release a retained macOS item reference.</summary>
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern void CFRelease(nint item);

    /// <summary>Manage item and content ownership during Keychain access.</summary>
    private static unsafe string? Keychain(string key, string? value)
    {
        var service = Encoding.UTF8.GetBytes(Service);
        var account = Encoding.UTF8.GetBytes(key);
        var password = Encoding.UTF8.GetBytes(value ?? "");
        fixed (byte* s = service, a = account, p = password)
        {
            var result = SecKeychainFindGenericPassword(0, (uint)service.Length, s, (uint)account.Length, a, out var length, out var data, out var item);
            if (result == -25300) // errSecItemNotFound
            {
                if (!string.IsNullOrEmpty(value) && SecKeychainAddGenericPassword(0, (uint)service.Length, s, (uint)account.Length, a, (uint)password.Length, p, 0) != 0)
                    throw new IOException();
                return null;
            }
            if (result != 0) throw new IOException();
            try
            {
                if (value == null) return Marshal.PtrToStringUTF8(data, checked((int)length));
                if ((value.Length == 0 ? SecKeychainItemDelete(item) : SecKeychainItemModifyAttributesAndData(item, 0, (uint)password.Length, p)) != 0)
                    throw new IOException();
                return null;
            }
            finally { SecKeychainItemFreeContent(0, data); CFRelease(item); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Credential
    {
        public uint Flags, Type;
        public char* Target;
        public nint Comment;
        public uint TimeLow, TimeHigh, Size;
        public byte* Blob;
        public uint Persist, Count;
        public nint Attributes, Alias, Username;
    }
    /// <summary>Read a Windows credential into native storage.</summary>
    [DllImport("advapi32", SetLastError = true)] private static extern unsafe int CredReadW(char* target, uint type, uint flags, out Credential* credential);
    /// <summary>Save the secret under its Windows target name.</summary>
    [DllImport("advapi32")] private static extern unsafe int CredWriteW(Credential* credential, uint flags);
    /// <summary>Delete the saved Windows credential.</summary>
    [DllImport("advapi32")] private static extern unsafe int CredDeleteW(char* target, uint type, uint flags);
    /// <summary>Free the buffer acquired by CredReadW.</summary>
    [DllImport("advapi32")] private static extern unsafe void CredFree(Credential* credential);

    /// <summary>Marshal the credential while keeping native memory alive.</summary>
    private static unsafe string? Windows(string key, string? value)
    {
        // Credential Manager compares target names case-insensitively.
        fixed (char* target = Service + "/" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key))))
        {
            if (value == null)
            {
                if (CredReadW(target, 1, 0, out var entry) == 0)
                {
                    if (Marshal.GetLastPInvokeError() == 1168) return null;
                    throw new IOException();
                }
                try { return Encoding.UTF8.GetString(entry->Blob, checked((int)entry->Size)); }
                finally { CredFree(entry); }
            }
            var bytes = Encoding.UTF8.GetBytes(value);
            fixed (byte* data = bytes)
            {
                var entry = new Credential { Type = 1, Target = target, Blob = data, Size = (uint)bytes.Length, Persist = 2 };
                if ((bytes.Length == 0 ? CredDeleteW(target, 1, 0) : CredWriteW(&entry, 0)) == 0) throw new IOException();
            }
            return null;
        }
    }
}
