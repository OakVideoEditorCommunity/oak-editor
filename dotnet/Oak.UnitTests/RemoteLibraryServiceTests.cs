using System.Net;
using System.Text.Json;
using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public class RemoteLibraryServiceTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Response = "";
        /// <summary>Capture management service traffic.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status) { Content = new StringContent(Response) };
        }
    }

    /// <summary>Assert the expected asynchronous service error.</summary>
    private static async Task<RemoteLibraryException> FetchFailsAsync(HttpStatusCode status, string body)
    {
        var handler = new StubHandler { Status = status, Response = body };
        var ex = await Assert.ThrowsAsync<RemoteLibraryException>(() =>
            RemoteLibraryService.FetchLibrariesAsync(new HttpClient(handler), "https://svc.example.com",
                "alice", "s3cret", default));
        Assert.DoesNotContain("s3cret", ex.Message);
        return ex;
    }

    /// <summary>Canonicalize accepted control-plane addresses.</summary>
    [Theory]
    [InlineData("https://svc.example.com", "https://svc.example.com")]
    [InlineData("https://svc.example.com/", "https://svc.example.com")]
    [InlineData("http://10.0.0.8:8080", "http://10.0.0.8:8080")]
    [InlineData("HTTPS://svc.example.com/Base/", "https://svc.example.com/Base")]
    [InlineData("https://svc.example.com:443", "https://svc.example.com")]
    [InlineData("http://[::1]:8080/", "http://[::1]:8080")]
    public void NormalizesServiceAddresses(string input, string expected) =>
        Assert.Equal(expected, RemoteLibraryService.NormalizeAddress(input));

    /// <summary>Restrict service URLs to supported forms.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("svc.example.com")]
    [InlineData("postgres://u@h/db")]
    [InlineData("quercusdb+pg://u@h/db")]
    [InlineData("ftp://svc.example.com")]
    [InlineData("https://user@svc.example.com")]
    [InlineData("https://user:pass@svc.example.com")]
    [InlineData("https://svc.example.com/?next=https://evil.example")]
    [InlineData("https://svc.example.com/#fragment")]
    [InlineData("https://svc.example.com/has space")]
    public void RejectsUnexpectedServiceAddresses(string? input)
    {
        var ex = Assert.Throws<ArgumentException>(() => RemoteLibraryService.NormalizeAddress(input!));
        Assert.DoesNotContain("pass", ex.Message);
    }

    /// <summary>Submit credentials to the login route.</summary>
    [Fact]
    public async Task PostsLoginToServiceRoute()
    {
        var handler = new StubHandler
        {
            Response = """{"databases":[{"database":"projects","connection_string":"postgresql://alice@db.internal:5432/projects","username":"alice","password":"db-strong-secret","schema_version":1}]}""",
        };
        var result = await RemoteLibraryService.FetchLibrariesAsync(new HttpClient(handler),
            "https://svc.example.com/base/", "alice", "s3cret", default);
        var library = Assert.Single(result);
        Assert.Equal("projects", library.Database);
        Assert.Equal("postgresql://alice@db.internal:5432/projects", library.ConnectionString);
        Assert.Equal("db-strong-secret", library.Password);
        Assert.Equal(1, library.SchemaVersion);
        Assert.NotNull(handler.Request);
        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://svc.example.com/base/api/v2/connect", handler.Request.RequestUri!.ToString());
        Assert.Equal("application/json", handler.Request.Content!.Headers.ContentType!.MediaType);
        using var body = System.Text.Json.JsonDocument.Parse(handler.Body!);
        Assert.Equal("alice", body.RootElement.GetProperty("username").GetString());
        Assert.Equal("s3cret", body.RootElement.GetProperty("password").GetString());
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
    }

    /// <summary>Preserve the administrator's library ordering.</summary>
    [Fact]
    public async Task MultipleLibrariesAreReturnedInServerOrder()
    {
        var handler = new StubHandler
        {
            Response = """{"databases":[{"database":"alpha","connection_string":"postgresql://alice@db.internal/alpha","username":"alice","password":"db-secret","schema_version":1},{"database":"beta","connection_string":"postgresql://alice@db.internal/beta","username":"alice","password":"db-secret","schema_version":1}]}""",
        };
        var result = await RemoteLibraryService.FetchLibrariesAsync(new HttpClient(handler),
            "https://svc.example.com", "alice", "management-secret", default);
        Assert.Equal(new[] { "alpha", "beta" }, result.Select(library => library.Database));
        Assert.All(result, library => Assert.Equal("db-secret", library.Password));
    }

    /// <summary>Connect with database credentials returned by the service.</summary>
    [Fact]
    public async Task ReturnedAddressConnectsDirectlyWithServiceIssuedDatabasePassword()
    {
        var handler = new StubHandler
        {
            Response = """{"databases":[{"database":"projects","connection_string":"postgresql://alice@db.internal/projects?sslmode=verify-full","username":"alice","password":"db-p%40ss:word","schema_version":1}]}""",
        };
        var result = await RemoteLibraryService.FetchLibrariesAsync(new HttpClient(handler),
            "https://svc.example.com", "alice", "management-password", default);
        var library = Assert.Single(result);
        var connection = PostgresLibrary.WithPassword(library.ConnectionString, library.Password);
        Assert.Equal("db.internal:5432/projects", connection.Destination);
        using var target = new LibraryTarget(connection);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            target.WriteLocation(writer);
            stream.Position = 0;
            using var reader = new BinaryReader(stream);
            string location = reader.ReadString();
            Assert.Contains("db-p%2540ss%3Aword", location);
            Assert.DoesNotContain("management-password", location);
        }
    }

    /// <summary>Distinguish authentication failure from service errors.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task LoginFailuresMapToUnauthorized(HttpStatusCode status) =>
        Assert.Equal(RemoteLibraryFailure.Unauthorized,
            (await FetchFailsAsync(status, "")).Kind);

    /// <summary>Identify temporary maintenance responses.</summary>
    [Fact]
    public async Task MaintenanceMapsToUnavailable() =>
        Assert.Equal(RemoteLibraryFailure.Unavailable,
            (await FetchFailsAsync(HttpStatusCode.ServiceUnavailable, "")).Kind);

    /// <summary>Keep login credentials on the original endpoint.</summary>
    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task RedirectsAreNeverFollowed(HttpStatusCode status) =>
        Assert.Equal(RemoteLibraryFailure.Redirected,
            (await FetchFailsAsync(status, """{"connection_string":"postgresql://alice@h/db"}""")).Kind);

    /// <summary>Map remaining HTTP failures to rejected requests.</summary>
    [Fact]
    public async Task OtherStatusesMapToRejected() =>
        Assert.Equal(RemoteLibraryFailure.Rejected,
            (await FetchFailsAsync(HttpStatusCode.InternalServerError, "")).Kind);

    /// <summary>Report unusable response structure.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("""{"other":1}""")]
    [InlineData("""{"databases":{}}""")]
    [InlineData("""{"databases":null}""")]
    [InlineData("""{"databases":[{"database":"db"}]}""")]
    [InlineData("""{"databases":[{"database":"db","connection_string":"postgresql://alice@h/db","username":"alice","schema_version":1}]}""")]
    [InlineData("""{"databases":[{"database":"db","connection_string":"postgresql://alice@h/db","username":"alice","password":"","schema_version":1}]}""")]
    public async Task MalformedAnswersMapToInvalidResponse(string body) =>
        Assert.Equal(RemoteLibraryFailure.InvalidResponse,
            (await FetchFailsAsync(HttpStatusCode.OK, body)).Kind);

    /// <summary>Reject unsafe connection metadata.</summary>
    [Theory]
    [InlineData("http://alice@h/db")]
    [InlineData("https://alice@h/db")]
    [InlineData("quercusdb+pg://alice@h/db")]
    [InlineData("file:///tmp/db")]
    [InlineData("postgresql://alice:s3cret@h/db")]
    [InlineData("postgresql://alice%3As3cret@h/db")]
    [InlineData("postgresql://alice:@h/db")]
    [InlineData("postgresql://bob@h/db")]
    [InlineData("postgresql://h/db")]
    [InlineData("postgresql://alice@h/")]
    [InlineData("postgresql://alice@h/db?project=secret")]
    [InlineData("postgresql://alice@h/other")]
    public async Task UntrustedAnswersAreRefused(string connectionString)
    {
        string body = $$"""{"databases":[{"database":"db","connection_string":{{JsonSerializer.Serialize(connectionString)}},"username":"alice","password":"database-secret","schema_version":1}]}""";
        var ex = await FetchFailsAsync(HttpStatusCode.OK, body);
        Assert.Equal(RemoteLibraryFailure.InvalidResponse, ex.Kind);
    }

    /// <summary>Avoid ambiguity between returned library names.</summary>
    [Fact]
    public async Task DuplicateDatabaseNamesAreRefused()
    {
        const string body = """{"databases":[{"database":"db","connection_string":"postgresql://alice@h/db","username":"alice","password":"database-secret","schema_version":1},{"database":"db","connection_string":"postgresql://alice@h/db","username":"alice","password":"database-secret","schema_version":1}]}""";
        var ex = await FetchFailsAsync(HttpStatusCode.OK, body);
        Assert.Equal(RemoteLibraryFailure.InvalidResponse, ex.Kind);
    }

    /// <summary>Require an approved database scheme.</summary>
    [Fact]
    public void ValidationRejectsUnexpectedSchemes() =>
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("http://alice@h/db", "alice"));

    /// <summary>Match the returned database user to the login.</summary>
    [Fact]
    public void ValidationAcceptsOnlyTheRequestedUser()
    {
        Assert.Equal("postgres://alice@h/db",
            RemoteLibraryService.ValidateConnectionString("postgres://alice@h/db", "alice"));
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("postgres://alice@h/db", "bob"));
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("postgres://h/db", "alice"));
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("postgres://alice:p@h/db", "alice"));
    }

    /// <summary>Limit plain HTTP warnings to external destinations.</summary>
    [Theory]
    [InlineData("https://svc.example.com", false)]
    [InlineData("http://127.0.0.1", false)]
    [InlineData("http://10.1.2.3", false)]
    [InlineData("http://192.168.0.9", false)]
    [InlineData("http://[::1]", false)]
    [InlineData("http://[fd00::9]", false)]
    [InlineData("http://203.0.113.7", true)]
    [InlineData("http://[2001:db8::7]", true)]
    public async Task PlainHttpWarnsOnlyOutsideTheLocalNetwork(string service, bool warn)
    {
        Assert.False(await RemoteLibraryService.NeedsInsecureWarningAsync("https://svc.example.com",
            (_, _) => throw new InvalidOperationException("https must not resolve"), default));
        Assert.Equal(warn, await RemoteLibraryService.NeedsInsecureWarningAsync(service, (_, _) =>
            Task.FromResult(Array.Empty<System.Net.IPAddress>()), default));
    }

    /// <summary>Evaluate all IPs behind a service name.</summary>
    [Fact]
    public async Task WarningChecksEveryResolvedAddress()
    {
        var local = System.Net.IPAddress.Parse("10.0.1.2");
        var external = System.Net.IPAddress.Parse("203.0.113.7");
        Assert.False(await RemoteLibraryService.NeedsInsecureWarningAsync("http://svc.internal",
            (_, _) => Task.FromResult(new[] { local }), default));
        Assert.True(await RemoteLibraryService.NeedsInsecureWarningAsync("http://svc.internal",
            (_, _) => Task.FromResult(new[] { local, external }), default));
    }

    /// <summary>Isolate saved credentials by user and service.</summary>
    [Fact]
    public void ServicePasswordKeyIsBoundToAddressAndUsername()
    {
        string key = PostgresPasswords.ServiceKey("https://svc.example.com", "alice");
        Assert.Equal(key, PostgresPasswords.ServiceKey("https://svc.example.com/", "alice"));
        Assert.Equal(key, PostgresPasswords.ServiceKey("https://svc.example.com:443", "alice"));
        foreach (var other in new[]
        {
            PostgresPasswords.ServiceKey("https://svc.example.com", "bob"),
            PostgresPasswords.ServiceKey("https://svc.example.com/base", "alice"),
            PostgresPasswords.ServiceKey("http://svc.example.com", "alice"),
            PostgresPasswords.ServiceKey("https://svc.example.com:8443", "alice"),
            PostgresPasswords.ServiceKey("https://other.example.com", "alice"),
        })
            Assert.NotEqual(key, other);
        Assert.Throws<ArgumentException>(() => PostgresPasswords.ServiceKey("https://svc.example.com", ""));
        Assert.Throws<ArgumentException>(() =>
            PostgresPasswords.ServiceKey("https://svc.example.com", "bad\u0001name"));
        Assert.Throws<ArgumentException>(() => PostgresPasswords.ServiceKey("postgres://u@h/db", "alice"));
    }

    /// <summary>Keep reusable connection metadata separate from secrets.</summary>
    [Fact]
    public void ServiceBookmarkRoundTripsWithoutSecrets()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(directory.FullName, "settings.json");
            var settings = new EditorPreferences(StartWithPostgres: true, LibraryService: "https://svc.example.com");
            settings.Save(file);
            Assert.Equal(settings, EditorPreferences.Read(file));
            string json = File.ReadAllText(file);
            Assert.Contains("\"libraryService\":\"https://svc.example.com\"", json);
            foreach (string invalid in new[]
            {
                "postgres://u@h/db", "https://u:p@svc.example.com", "https://svc.example.com/?x=1",
                "ftp://svc.example.com", "https://svc.example.com/#f",
            })
                Assert.Throws<ArgumentException>(() => (settings with { LibraryService = invalid }).Save(file));
            Assert.Equal(settings, EditorPreferences.Read(file));
        }
        finally { directory.Delete(true); }
    }

    /// <summary>Restore both the selected database and startup workflow.</summary>
    [Fact]
    public void LibraryStartupModeAndDatabaseRoundTrip()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(directory.FullName, "settings.json");
            var remote = new EditorPreferences(StartWithPostgres: true, LibraryService: "https://svc.example.com",
                LibraryUser: "alice", LibraryDatabase: "oak_feature", LibraryUseService: true);
            remote.Save(file);
            var restored = EditorPreferences.Read(file);
            Assert.True(restored.StartWithPostgres);
            Assert.True(restored.LibraryUseService);
            Assert.Equal("oak_feature", restored.LibraryDatabase);
            (restored with { StartWithPostgres = false }).Save(file);
            restored = EditorPreferences.Read(file);
            Assert.False(restored.StartWithPostgres);
            Assert.Equal("oak_feature", restored.LibraryDatabase);
            Assert.Throws<ArgumentException>(() => (remote with { LibraryDatabase = "bad/name" }).Save(file));
        }
        finally { directory.Delete(true); }
    }
}
