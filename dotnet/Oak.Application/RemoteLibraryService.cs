using System.Net;
using System.Text.Json;

namespace Oak.Application;

public enum RemoteLibraryFailure
{
    InvalidAddress, Unauthorized, Unavailable, Redirected, Rejected, InvalidResponse, Network,
}

/// <summary>The management service answer never becomes the login. Only a
/// PostgreSQL address for the exact requested user, without an embedded
/// password, is accepted. The service-issued database password is kept
/// separate from the management password.</summary>
public sealed class RemoteLibraryException : Exception
{
    public RemoteLibraryFailure Kind { get; }
    /// <summary>Preserve a failure category without including connection details.</summary>
    internal RemoteLibraryException(RemoteLibraryFailure kind) : base(kind.ToString()) => Kind = kind;
}

/// <summary>A validated project database and its service-issued direct-login
/// credentials. This is a class rather than a record so diagnostic formatting
/// never includes the database password.</summary>
public sealed class RemoteLibrary
{
    public string Database { get; }
    public string ConnectionString { get; }
    public string Username { get; }
    public string Password { get; }
    public int SchemaVersion { get; }

    /// <summary>Associate returned database credentials with one library and schema version.</summary>
    internal RemoteLibrary(string database, string connectionString, string username, string password, int schemaVersion)
    {
        Database = database;
        ConnectionString = connectionString;
        Username = username;
        Password = password;
        SchemaVersion = schemaVersion;
    }
}

/// <summary>Client half of the remote project library management service. The
/// service hands out accessible library addresses and database credentials;
/// Oak always connects directly with <see cref="PostgresLibrary"/>.</summary>
public static class RemoteLibraryService
{
    public const string Route = "/api/v2/connect";

    /// <summary>Normalize the control-plane address before appending API paths.</summary>
    public static string NormalizeAddress(string address)
    {
        // Report invalid service input without echoing the supplied URI.
        static ArgumentException Invalid() => new("Invalid service address", nameof(address));
        if (string.IsNullOrWhiteSpace(address) || address.Length > 2048 || address.Trim().Length == 0 ||
            address.Any(char.IsControl) || address.Trim().Any(char.IsWhiteSpace)) throw Invalid();
        string trimmed = address.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.Port == 0 ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) throw Invalid();
        string host = uri.IdnHost;
        if (host.Contains('%') || host.Contains('/')) throw Invalid();
        if (uri.HostNameType == UriHostNameType.IPv6) host = "[" + host + "]";
        string root = uri.Scheme + "://" + host + (uri.IsDefaultPort ? "" : ":" + uri.Port);
        string path = uri.AbsolutePath.TrimEnd('/');
        return path.Length == 0 ? root : root + path;
    }

    /// <summary>Append the connection route to the normalized base.</summary>
    public static Uri ConnectUri(string address) => new(NormalizeAddress(address) + Route);

    /// <summary>Resolve host addresses before warning about unprotected access.</summary>
    public static Task<bool> NeedsInsecureWarningAsync(string address, CancellationToken token) =>
        NeedsInsecureWarningAsync(address, Dns.GetHostAddressesAsync, token);

    /// <summary>Check service exposure with an injectable resolver.</summary>
    internal static async Task<bool> NeedsInsecureWarningAsync(string address,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken token)
    {
        var uri = new Uri(NormalizeAddress(address));
        if (uri.Scheme == "https") return false;
        if (IPAddress.TryParse(uri.IdnHost, out var ip)) return !PostgresLibrary.IsLocal(ip);
        var addresses = await resolve(uri.IdnHost, token);
        return addresses.Any(a => !PostgresLibrary.IsLocal(a));
    }

    /// <summary>POSTs the management login and returns every validated
    /// accessible library. Redirects are never followed so credentials cannot
    /// cross hosts. No returned password is written to a connection string.</summary>
    public static async Task<IReadOnlyList<RemoteLibrary>> FetchLibrariesAsync(HttpClient http, string address,
        string username, string password, CancellationToken token)
    {
        string service = NormalizeAddress(address);
        if (username.Length == 0) throw new ArgumentException("Username required", nameof(username));
        using var request = new HttpRequestMessage(HttpMethod.Post, ConnectUri(service));
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("username", username);
            writer.WriteString("password", password);
            writer.WriteEndObject();
        }
        request.Content = new ByteArrayContent(buffer.ToArray());
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
            { CharSet = "utf-8" };
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            throw new RemoteLibraryException(RemoteLibraryFailure.Network);
        }
        using (response)
        {
            int code = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new RemoteLibraryException(RemoteLibraryFailure.Unauthorized);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                throw new RemoteLibraryException(RemoteLibraryFailure.Unavailable);
            if (code is >= 300 and < 400) throw new RemoteLibraryException(RemoteLibraryFailure.Redirected);
            if (code != 200) throw new RemoteLibraryException(RemoteLibraryFailure.Rejected);
            return await ReadLibraries(response, username, token).ConfigureAwait(false);
        }
    }

    /// <summary>Validate the library list before offering connections in the editor.</summary>
    private static async Task<IReadOnlyList<RemoteLibrary>> ReadLibraries(HttpResponseMessage response,
        string username, CancellationToken token)
    {
        const int maximumBytes = 1024 * 1024;
        if (response.Content.Headers.ContentLength is > maximumBytes)
            throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
        byte[] bytes;
        try
        {
            bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            throw new RemoteLibraryException(RemoteLibraryFailure.Network);
        }
        if (bytes.Length > maximumBytes) throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("databases", out var items) || items.ValueKind != JsonValueKind.Array)
                throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
            var libraries = new List<RemoteLibrary>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("database", out var databaseField) || databaseField.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("connection_string", out var connectionField) || connectionField.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("username", out var usernameField) || usernameField.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("password", out var passwordField) || passwordField.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("schema_version", out var versionField) || !versionField.TryGetInt32(out int version) || version <= 0)
                    throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
                string? database = databaseField.GetString();
                string? connectionString = connectionField.GetString();
                string? returnedUsername = usernameField.GetString();
                string? databasePassword = passwordField.GetString();
                if (string.IsNullOrEmpty(database) || database.Length > 63 || database.Any(char.IsControl) ||
                    string.IsNullOrEmpty(connectionString) || returnedUsername != username ||
                    string.IsNullOrEmpty(databasePassword) || databasePassword.Length > 512 || databasePassword.Any(char.IsControl) ||
                    !names.Add(database)) throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
                connectionString = ValidateConnectionString(connectionString, username);
                var uri = new Uri(PostgresLibrary.Parse(connectionString).EngineUri);
                if (Uri.UnescapeDataString(uri.AbsolutePath) != "/" + database)
                    throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
                libraries.Add(new RemoteLibrary(database, connectionString, username, databasePassword, version));
            }
            return libraries;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
        }
    }

    /// <summary>Accept only the PostgreSQL schemes a server may hand out, a
    /// userinfo naming exactly <paramref name="username"/> and no embedded
    /// password, and the TLS policies <see cref="PostgresLibrary"/> allows.</summary>
    public static string ValidateConnectionString(string connectionString, string username)
    {
        // Reject invalid connection metadata without exposing passwords.
        static RemoteLibraryException Invalid() => new(RemoteLibraryFailure.InvalidResponse);
        if (string.IsNullOrWhiteSpace(connectionString) || connectionString.Length > 8192)
            throw new ArgumentException("Invalid connection string", nameof(connectionString));
        int separator = connectionString.IndexOf("://", StringComparison.Ordinal);
        if (separator < 0 || connectionString[..separator].ToLowerInvariant() is not ("postgresql" or "postgres"))
            throw Invalid();
        PostgresLibrary parsed;
        try { parsed = PostgresLibrary.Parse(connectionString.Trim()); }
        catch (ArgumentException error) { throw new ArgumentException(error.Message, nameof(connectionString), error); }
        var uri = new Uri(parsed.EngineUri);
        string user = uri.GetComponents(UriComponents.UserInfo, UriFormat.UriEscaped);
        if (user.Length == 0 || Uri.UnescapeDataString(user).Contains(':') ||
            Uri.UnescapeDataString(user) != username) throw Invalid();
        return connectionString.Trim();
    }
}
