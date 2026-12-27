using System.Net;

namespace Oak.Application;

/// <summary>Ephemeral PostgreSQL location. Do not log EngineUri or persist
/// the address in recent projects, error messages or workspace settings.</summary>
public sealed class PostgresLibrary
{
    internal string EngineUri { get; }
    /// <summary>Keep the parsed connection string separate from its display representation.</summary>
    private PostgresLibrary(string address) => EngineUri = address;
    /// <summary>Show the actual destination without userinfo or query
    /// parameters. Use the same normalized host as the native connection.</summary>
    public string Destination
    {
        get
        {
            var uri = new Uri(EngineUri);
            return uri.Authority + uri.AbsolutePath;
        }
    }

    /// <summary>Normalize IPv4-mapped addresses before testing network scope.</summary>
    internal static bool IsLocal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 16) return ip.IsIPv6LinkLocal || (bytes[0] & 0xfe) == 0xfc;
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
            || bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 169 && bytes[1] == 254;
    }

    /// <summary>Resolve the host before deciding whether to warn.</summary>
    public Task<bool> NeedsWarningAsync(CancellationToken token) =>
        NeedsWarningAsync(Dns.GetHostAddressesAsync, token);

    /// <summary>Evaluate transport exposure across resolved addresses using an injectable
    /// resolver.</summary>
    internal async Task<bool> NeedsWarningAsync(
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken token)
    {
        var uri = new Uri(EngineUri);
        if (TlsMode(uri.Query.TrimStart('?')) is "verify-full" or "verify-ca") return false;
        if (IPAddress.TryParse(uri.IdnHost, out var ip)) return !IsLocal(ip);
        var addresses = await resolve(uri.IdnHost, token);
        return addresses.Any(a => !IsLocal(a));
    }

    /// <summary>Keep credentials out of diagnostic output.</summary>
    public override string ToString() => "PostgreSQL";

    // Only the dedicated preferences field can opt in to remembering a
    // server. Do not infer a safe address by stripping parts of a secret.
    /// <summary>Reject passwords embedded in a persistent bookmark.</summary>
    public static void ValidateBookmark(string address)
    {
        var parsed = Parse(address);
        var authority = parsed.EngineUri["quercusdb+pg://".Length..].Split('/')[0];
        int at = authority.IndexOf('@');
        if (at >= 0 && Uri.UnescapeDataString(authority[..at]).Contains(':'))
            throw new ArgumentException("Do not save passwords in the library address", nameof(address));
    }

    /// <summary>Separate the secret from the displayable address.</summary>
    public static (string Address, string? Password) SplitPassword(string address)
    {
        int start = address.IndexOf("://", StringComparison.Ordinal) + 3;
        if (start < 3) return (address, null);
        int at = address.IndexOf('@', start);
        if (at < 0 || at > address.IndexOf('/', start)) return (address, null);
        int colon = address.IndexOf(':', start, at - start);
        if (colon < 0) return (address, null);
        return (address.Remove(colon, at - colon), Uri.UnescapeDataString(address[(colon + 1)..at]));
    }

    /// <summary>Recombine a validated bookmark and its separately stored password.</summary>
    public static PostgresLibrary WithPassword(string address, string password)
    {
        ValidateBookmark(address);
        if (string.IsNullOrEmpty(password)) return Parse(address);
        int at = address.IndexOf('@');
        if (at < 0 || at > address.IndexOf('/', address.IndexOf("://", StringComparison.Ordinal) + 3))
            throw new ArgumentException("Specify a username in the library address");
        return Parse(address.Insert(at, ":" + Uri.EscapeDataString(password)));
    }

    /// <summary>Parse TLS policy independently of the database name.</summary>
    private static string TlsMode(string policy)
    {
        // Report malformed TLS options without echoing credentials.
        static ArgumentException Invalid() => new("Invalid PostgreSQL TLS options", "address");
        if (string.IsNullOrEmpty(policy)) return "prefer";
        string mode = "prefer";
        bool sawMode = false, sawCert = false, sawKey = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string part in policy.Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || pair[0].Length == 0 || !seen.Add(pair[0])) throw Invalid();
            string value = Uri.UnescapeDataString(pair[1]);
            switch (pair[0])
            {
                case "sslmode":
                    if (sawMode || value is not ("prefer" or "disable" or "require" or "verify-ca" or "verify-full")) throw Invalid();
                    sawMode = true;
                    mode = value;
                    break;
                case "sslrootcert":
                    if (!ValidCertificatePath(value)) throw Invalid();
                    break;
                case "sslcert":
                    sawCert = true;
                    if (!ValidCertificatePath(value)) throw Invalid();
                    break;
                case "sslkey":
                    sawKey = true;
                    if (!ValidCertificatePath(value)) throw Invalid();
                    break;
                default: throw Invalid();
            }
        }
        if (sawCert != sawKey) throw Invalid();
        return mode;
    }

    /// <summary>Check a supplied certificate path for invalid characters.</summary>
    private static bool ValidCertificatePath(string value) =>
        value.Length > 0 && !value.Any(char.IsControl) &&
        (value[0] == '/' || value.Length > 2 && char.IsLetter(value[0]) && value[1] == ':' && value[2] == '/');

    /// <summary>Validate the URI before handing it to the engine.</summary>
    public static PostgresLibrary Parse(string address)
    {
        // Keep malformed connection details out of errors.
        static ArgumentException Invalid() => new("Invalid PostgreSQL library address", "address");
        if (string.IsNullOrWhiteSpace(address) || address.Length > 8192 || address.Any(char.IsWhiteSpace)
            || address.Any(char.IsControl) || address.Contains('#') || address.Contains('\\')) throw Invalid();
        for (int i = 0; i < address.Length; i++)
            if (address[i] == '%' && (i + 2 >= address.Length || !Uri.IsHexDigit(address[i + 1]) || !Uri.IsHexDigit(address[i + 2])))
                throw Invalid();
        int separator = address.IndexOf("://", StringComparison.Ordinal);
        if (separator < 0 || address[..separator].ToLowerInvariant() is not ("postgresql" or "postgres" or "quercusdb+pg"))
            throw Invalid();
        string body = address[(separator + 3)..];
        int slash = body.IndexOf('/');
        if (slash <= 0 || body[..slash].Contains('?') || body[..slash].EndsWith(':') || body[..slash].Count(c => c == '@') > 1 ||
            !Uri.TryCreate("postgresql://" + body, UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 || uri.Port == 0 || Uri.UnescapeDataString(body).Any(char.IsControl)) throw Invalid();
        var path = body[slash..].Split('?', 2);
        if (path[0].Length <= 1 || path[0].IndexOf('/', 1) >= 0 || Uri.UnescapeDataString(path[0][1..]) is "." or "..")
            throw Invalid();
        // Query keys such as host and ssl-mode override the authority in
        // SQLx. Only allow a single TLS mode, including worker round trips.
        var policy = path.Length == 2 ? path[1] : "sslmode=prefer";
        if (path.Length == 2 && policy.Length == 0) throw Invalid();
        _ = TlsMode(policy);
        try
        {
            var user = uri.GetComponents(UriComponents.UserInfo, UriFormat.UriEscaped);
            if (user.StartsWith(':') || (user.Length == 0 && body[..slash].Contains('@'))) throw Invalid();
            var host = uri.IdnHost;
            if (host.Contains('%') || host.Contains('/')) throw Invalid();
            if (uri.HostNameType == UriHostNameType.IPv6) host = "[" + host + "]";
            int port = uri.Port < 0 ? 5432 : uri.Port;
            string auth = user.Length == 0 ? "" : user + "@";
            return new($"quercusdb+pg://{auth}{host}:{port}{path[0]}?{policy}");
        }
        catch (UriFormatException) { throw Invalid(); }
    }
}
