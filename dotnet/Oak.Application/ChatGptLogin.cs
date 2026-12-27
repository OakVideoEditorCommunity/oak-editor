using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Oak.Application;

/// <summary>OpenAI public-client registration for one local ChatGPT profile. No Codex files are accessed.</summary>
public sealed class ChatGptLogin
{
    private const string Issuer = "https://auth.openai.com";
    private const string Accounts = Issuer + "/api/accounts/";
    private const string Resource = "https://api.openai.com/v1";
    private const string Register = "dynamic_agent_client";
    public static readonly Uri Endpoint = new(Resource + "/responses");
    internal static readonly Uri Models = new(Resource + "/models");
    private readonly string directory;
    private readonly HttpClient http;

    /// <summary>Tests supply an isolated profile and a simulated authorization server.</summary>
    internal ChatGptLogin(string directory, HttpClient http)
    {
        this.directory = directory;
        this.http = http;
    }

    public static ChatGptLogin Current { get; } = new(OakPaths.Current.Config, new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 256 * 1024 });
    private string Profile => Path.Combine(directory, "chatgpt-session.json");
    public bool SignedIn => File.Exists(Profile);

    /// <summary>Serialize refresh-token rotation across running editor instances.</summary>
    private async Task<FileStream> LockAsync(CancellationToken cancel)
    {
        Directory.CreateDirectory(directory);
        for (int i = 0; ; i++)
        {
            cancel.ThrowIfCancellationRequested();
            try { return File.Open(Profile + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
            catch (IOException) when (i < 300) { await Task.Delay(100, cancel).ConfigureAwait(false); }
        }
    }

    /// <summary>Read required scalar fields without propagating private server values in errors.</summary>
    private static string Required(JsonNode node, string name) =>
        (string?)node[name] is { Length: > 0 } value ? value : throw new InvalidDataException("Invalid OAuth response");

    /// <summary>Use independent high-entropy values for CSRF, replay and PKCE protection.</summary>
    private static string RandomValue() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    // Treat an unusable profile as a fresh registration. Compare the original
    // file again before writing so a second editor cannot lose a newer login.
    private static JsonObject? PriorSession(string? raw)
    {
        if (raw == null) return null;
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject record) return null;
            Required(record, "client_id");
            Required(record, "sub");
            return record;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Bind the loopback callback before launching the system browser.</summary>
    public async Task SignInAsync(Action<string> open, CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var token = deadline.Token;
        string hostFile = Path.Combine(directory, "chatgpt-host");
        string host;
        string? original;
        using (await LockAsync(token))
        {
            if (!File.Exists(hostFile)) AiSettingsStore.WritePrivate(hostFile, "urn:uuid:" + Guid.NewGuid());
            host = File.ReadAllText(hostFile);
            original = SignedIn ? File.ReadAllText(Profile) : null;
        }
        var prior = PriorSession(original);
        string client = prior == null ? Register : Required(prior, "client_id");
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        string origin = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        probe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add(origin);
        listener.Start();
        string redirect = origin + "auth/callback";
        string state = RandomValue(), nonce = RandomValue(), verifier = RandomValue();
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = client, ["response_type"] = "code", ["redirect_uri"] = redirect,
            ["ext_agent_host_id"] = host, ["state"] = state, ["nonce"] = nonce, ["resource"] = Resource,
            ["scope"] = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct",
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        };
        if (prior == null) fields["agent_name_hint"] = "Oak";
        using var form = new FormUrlEncodedContent(fields);
        open(Accounts + "authorize?" + await form.ReadAsStringAsync(token));
        using var stopListener = token.Register(listener.Stop);
        string code;
        while (true)
        {
            HttpListenerContext callback;
            try { callback = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
            using var response = callback.Response;
            // HTTP.sys can reset an outstanding chunked response when the one-shot
            // listener stops. Send a finite response and close the connection after it.
            response.KeepAlive = false;
            response.ContentLength64 = 0;
            var query = callback.Request.QueryString;
            if (callback.Request.HttpMethod != "GET" || callback.Request.Url?.AbsolutePath != "/auth/callback" ||
                query["state"] != state)
            {
                response.StatusCode = 400;
                continue;
            }
            response.Headers["Cache-Control"] = "no-store";
            response.ContentType = "text/plain; charset=utf-8";
            code = query["code"] ?? "";
            string issued = query["client_id"] ?? client;
            bool denied = query["error"] != null || code.Length == 0 || issued is "" or Register ||
                (prior != null && issued != client);
            response.StatusCode = denied ? 400 : 200;
            var page = denied ? "Oak — Sign-in denied. Return to the editor."u8.ToArray()
                : "Oak — You can return to the editor."u8.ToArray();
            response.ContentLength64 = page.Length;
            await response.OutputStream.WriteAsync(page, token);
            if (denied) throw new InvalidOperationException("OAuth denied");
            client = issued;
            break;
        }
        listener.Stop();
        var record = await ExchangeAsync(client, new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code,
            ["code_verifier"] = verifier, ["redirect_uri"] = redirect
        }, null, token);
        var keys = JsonNode.Parse(await http.GetByteArrayAsync(Issuer + "/.well-known/jwks.json", token))!;
        string subject = Verify(Required(record, "id_token"), keys["keys"]!.AsArray(), client, nonce);
        if (prior != null && subject != Required(prior, "sub")) throw new InvalidDataException("Account mismatch");
        record["sub"] = subject;
        using var locked = await LockAsync(token);
        record.Remove("id_token");
        if ((SignedIn ? File.ReadAllText(Profile) : null) != original)
            throw new InvalidOperationException("Account changed");
        AiSettingsStore.WritePrivate(Profile, record.ToJsonString());
    }

    /// <summary>Trust only OpenAI's signed identity bound to this registration and authorization attempt.</summary>
    internal static string Verify(string jwt, JsonArray keys, string client, string nonce)
    {
        var parts = jwt.Split('.');
        if (parts.Length != 3) throw new InvalidDataException("Invalid ID token");
        var header = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!;
        string kid = Required(header, "kid");
        var key = keys.Single(k => (string?)k?["kid"] == kid)!;
        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters { Modulus = Base64Url.DecodeFromChars(Required(key, "n")),
            Exponent = Base64Url.DecodeFromChars(Required(key, "e")) });
        if ((string?)header["alg"] != "RS256" || !rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]),
                Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Invalid ID signature");
        var claims = JsonNode.Parse(Base64Url.DecodeFromChars(parts[1]))!;
        bool audience = claims["aud"] is JsonArray list ? list.Any(a => (string?)a == client) &&
            (list.Count == 1 || (string?)claims["azp"] == client) : (string?)claims["aud"] == client;
        if (!audience || (string?)claims["iss"] != Issuer || (string?)claims["nonce"] != nonce ||
            ((long?)claims["exp"] ?? 0) <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            throw new InvalidDataException("Invalid ID claims");
        return Required(claims, "sub");
    }

    /// <summary>Refresh grants may omit the unchanged scope and refresh token.</summary>
    private async Task<JsonObject> ExchangeAsync(string client, Dictionary<string, string> fields,
        JsonNode? prior, CancellationToken cancel)
    {
        fields["resource"] = Resource;
        fields["client_id"] = client;
        using var form = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync(Accounts + "oauth/token", form, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var data = JsonNode.Parse(await response.Content.ReadAsByteArrayAsync(cancel))!.AsObject();
        var scope = (string?)data["scope"] ?? (string?)prior?["scope"] ?? "";
        if (!scope.Split(' ').Contains("chatgpt.tokens.use.direct") ||
            !string.Equals((string?)data["token_type"], "Bearer", StringComparison.OrdinalIgnoreCase) ||
            (long?)data["expires_in"] is not > 0) throw new InvalidDataException("ChatGPT plan access unavailable");
        var record = new JsonObject
        {
            ["client_id"] = client, ["scope"] = scope, ["access_token"] = Required(data, "access_token"),
            ["expires"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (long)data["expires_in"]!,
            ["refresh_token"] = (string?)data["refresh_token"] ?? (string?)prior?["refresh_token"],
            ["sub"] = (string?)prior?["sub"]
        };
        if (prior == null) record["id_token"] = Required(data, "id_token");
        Required(record, "refresh_token");
        return record;
    }

    /// <summary>Reload after acquiring the lock so concurrent requests share a single refresh.</summary>
    internal async Task<string> AccessAsync(CancellationToken cancel)
    {
        using var locked = await LockAsync(cancel).ConfigureAwait(false);
        if (!SignedIn) throw new InvalidOperationException("AI_NOT_CONFIGURED");
        var profile = JsonNode.Parse(File.ReadAllText(Profile))!;
        if (((long?)profile["expires"] ?? 0) <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60)
        {
            profile = await ExchangeAsync(Required(profile, "client_id"), new()
            {
                ["grant_type"] = "refresh_token", ["refresh_token"] = Required(profile, "refresh_token")
            }, profile, cancel).ConfigureAwait(false);
            AiSettingsStore.WritePrivate(Profile, profile.ToJsonString());
        }
        return Required(profile, "access_token");
    }

    /// <summary>Local logout must work even if the server cannot revoke the token.</summary>
    public async Task SignOutAsync(CancellationToken cancel)
    {
        using var locked = await LockAsync(cancel).ConfigureAwait(false);
        if (!SignedIn) return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Profile)) is JsonObject profile)
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = Required(profile, "client_id"), ["token"] = Required(profile, "refresh_token"),
                    ["token_type_hint"] = "refresh_token"
                });
                using var response = await http.PostAsync(Accounts + "oauth/revoke", form, cancel).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException
            or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            // Best effort only. Explicit cancellation and local deletion errors still propagate.
        }
        cancel.ThrowIfCancellationRequested();
        File.Delete(Profile);
    }
}
