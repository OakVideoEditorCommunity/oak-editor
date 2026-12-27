using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public class PostgresLibraryTests
{
    /// <summary>Limit warnings to external destinations without verification.</summary>
    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.10.0.1", false)]
    [InlineData("192.168.0.1", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("169.254.1.1", false)]
    [InlineData("[::1]", false)]
    [InlineData("[fd00::1]", false)]
    [InlineData("[fc00::1]", false)]
    [InlineData("[fe80::1]", false)]
    [InlineData("[::ffff:192.168.1.1]", false)]
    [InlineData("[::ffff:8.8.8.8]", true)]
    [InlineData("[2001:db8::1]", true)]
    public async Task WarnsOnlyForUnverifiedExternalHosts(string host, bool warn)
    {
        foreach (string mode in new[] { "", "?sslmode=disable", "?sslmode=prefer", "?sslmode=require" })
            Assert.Equal(warn, await PostgresLibrary.Parse($"postgres://{host}/db{mode}").NeedsWarningAsync(default));
        foreach (string mode in new[] { "verify-full", "verify-ca" })
            Assert.False(await PostgresLibrary.Parse($"postgres://{host}/db?sslmode={mode}").NeedsWarningAsync(default));
    }

    /// <summary>Check every IP returned for a host.</summary>
    [Fact]
    public async Task ChecksAllResolvedAddresses()
    {
        var db = PostgresLibrary.Parse("postgres://user@db.example/db");
        var local = System.Net.IPAddress.Parse("10.0.1.2");
        Assert.False(await db.NeedsWarningAsync((_, _) => Task.FromResult(new[] { local, System.Net.IPAddress.IPv6Loopback }), default));
        Assert.True(await db.NeedsWarningAsync((_, _) => Task.FromResult(new[] { local, System.Net.IPAddress.Parse("2001:db8::1") }), default));
    }

    /// <summary>Accept supported certificate file parameters.</summary>
    [Theory]
    [InlineData("postgres://user@localhost/db?sslmode=verify-full&sslrootcert=%2Ftls%2Fca.crt&sslcert=%2Ftls%2Fclient.crt&sslkey=%2Ftls%2Fclient.key")]
    [InlineData("postgres://user@localhost/db?sslrootcert=C%3A%2Ftls%2Fca.crt&sslcert=C%3A%2Ftls%2Fclient.crt&sslkey=C%3A%2Ftls%2Fclient.key&sslmode=verify-ca")]
    public void AcceptsTLSCertificatePaths(string address) =>
        Assert.NotNull(PostgresLibrary.Parse(address));

    /// <summary>Avoid redundant warnings on verified connections.</summary>
    [Fact]
    public async Task VerifiedTLSWithCertificatePathsNeedsNoWarning()
    {
        var library = PostgresLibrary.Parse("postgres://user@[2001:db8::1]/db?sslmode=verify-full&sslrootcert=%2Ftls%2Fca.crt&sslcert=%2Ftls%2Fclient.crt&sslkey=%2Ftls%2Fclient.key");
        Assert.False(await library.NeedsWarningAsync(default));
    }

    /// <summary>Validate certificate paths before use.</summary>
    [Theory]
    [InlineData("postgres://localhost/db?sslrootcert=relative.crt")]
    [InlineData("postgres://localhost/db?sslrootcert=%2Ftls%2Fca.crt&sslrootcert=%2Ftls%2Fother.crt")]
    [InlineData("postgres://localhost/db?sslcert=%2Ftls%2Fclient.crt")]
    [InlineData("postgres://localhost/db?sslkey=%2Ftls%2Fclient.key")]
    [InlineData("postgres://localhost/db?sslrootcert=")]
    public void RejectsInvalidTLSCertificatePaths(string address) =>
        Assert.Throws<ArgumentException>(() => PostgresLibrary.Parse(address));

    /// <summary>Translate accepted connection forms to database targets.</summary>
    [Theory]
    [InlineData("postgres://u:p%40ss@[2001:db8::1]/db?sslmode=verify-full", "quercusdb+pg://u:p%40ss@[2001:db8::1]:5432/db?sslmode=verify-full")]
    [InlineData("postgresql://u:p@localhost:6543/db", "quercusdb+pg://u:p@localhost:6543/db?sslmode=prefer")]
    [InlineData("quercusdb+pg://u:p@localhost/db", "quercusdb+pg://u:p@localhost:5432/db?sslmode=prefer")]
    [InlineData("postgres://localhost/db", "quercusdb+pg://localhost:5432/db?sslmode=prefer")]
    [InlineData("postgres://oak@localhost/db", "quercusdb+pg://oak@localhost:5432/db?sslmode=prefer")]
    public void ConvertsValidAddresses(string input, string expected)
    {
        var result = PostgresLibrary.Parse(input);
        using var target = new LibraryTarget(result);
        Assert.True(target.Remote);
        Assert.Equal("PostgreSQL", target.Path);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        target.WriteLocation(writer);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        Assert.Equal(expected, reader.ReadString());
        target.Dispose();
        Assert.Throws<ObjectDisposedException>(() => target.Verify());
        Assert.Equal("PostgreSQL", result.ToString());
    }

    /// <summary>Reject malformed database destinations.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("postgres://localhost?host=other/db")]
    [InlineData("postgres://%2Ftmp/db")]
    [InlineData("postgres://localhost/db?host=other")]
    [InlineData("postgres://localhost/db?ssl-mode=disable")]
    [InlineData("postgres://localhost/db?sslmode=verify-full&sslmode=disable")]
    [InlineData("postgres://localhost/db?")]
    [InlineData("postgres://localhost:/db")]
    [InlineData("postgres://localhost/db/other")]
    [InlineData("postgres://localhost/..")]
    [InlineData("postgres://localhost/%2e")]
    [InlineData("postgres://localhost/db%")]
    [InlineData("postgres://localhost/db%fZ")]
    [InlineData("postgres://@localhost/db")]
    [InlineData("postgres://:secret@localhost/db")]
    [InlineData("postgres://a@b@localhost/db")]
    [InlineData("postgres:///db")]
    [InlineData("postgres://host")]
    [InlineData("postgres://host/db\0")]
    [InlineData("postgres://host/db\\path")]
    [InlineData("missing")]
    [InlineData("postgres://localhost/bad name")]
    [InlineData(" ")]
    [InlineData("http://u:p@localhost/db")]
    [InlineData("postgres://u:p@localhost:abc/db")]
    [InlineData("postgres://u:p@localhost:0/db")]
    [InlineData("postgres://u:p@localhost:65536/db")]
    [InlineData("postgres://u:p@localhost/db#secret")]
    [InlineData("postgres://u:p@localhost/db?project=secret")]
    [InlineData("postgres://u:p@localhost/db?%70roject=secret")]
    [InlineData("postgres://u:p@localhost/db?%2570roject=secret")]
    [InlineData("postgres://u:p%0Ass@localhost/db")]
    [InlineData("postgres://u:p%ZZss@localhost/db")]
    [InlineData("postgres://u:p@localhost/")]
    public void RejectsInvalidAddresses(string? input)
    {
        var ex = Assert.Throws<ArgumentException>(() => PostgresLibrary.Parse(input!));
        Assert.Equal("address", ex.ParamName);
    }

    /// <summary>Keep secrets out of saved addresses.</summary>
    [Theory]
    [InlineData("postgres://u:secret@host/db")]
    [InlineData("postgres://u%3Asecret@host/db")]
    [InlineData("postgres://u:@host/db")]
    [InlineData("postgres://u@host/db?password=secret")]
    public void RejectSecretsBeforeSaving(string address)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "settings.json");
            var settings = new EditorPreferences(StartWithPostgres: true, PostgresBookmark: "postgres://u@host/db");
            settings.Save(file);
            Assert.Throws<ArgumentException>(() => (settings with { PostgresBookmark = address }).Save(file));
            Assert.Equal(settings, EditorPreferences.Read(file));
            Assert.DoesNotContain("secret", File.ReadAllText(file));
        }
        finally { directory.Delete(true); }
    }

    /// <summary>Scope the separately stored password to one destination.</summary>
    [Fact]
    public void PasswordIsSeparateAndBoundToDestination()
    {
        var (address, password) = PostgresLibrary.SplitPassword("postgres://oak:p%40ss%3A@[::1]/db");
        Assert.Equal("postgres://oak@[::1]/db", address);
        Assert.Equal("p@ss:", password);
        var key = PostgresPasswords.Key(address);
        Assert.Equal(key, PostgresPasswords.Key("postgresql://oak@[::1]:5432/db?sslmode=prefer"));
        foreach (var other in new[] { "user@[::1]/db", "oak@[::2]/db", "oak@[::1]:5433/db", "oak@[::1]/db2", "oak@[::1]/db?sslmode=disable" })
            Assert.NotEqual(key, PostgresPasswords.Key("postgres://" + other));
        Assert.Throws<ArgumentException>(() => PostgresPasswords.Key("postgres://oak:secret@localhost/db"));
    }

    /// <summary>Avoid double encoding session credentials.</summary>
    [Fact]
    public void SessionPasswordIsEscapedExactlyOnce()
    {
        const string location = "postgres://user@[::1]/db";
        var connection = PostgresLibrary.WithPassword(location, ":@/%?#");
        Assert.Equal("[::1]:5432/db", connection.Destination);
        Assert.Equal("localhost:5432/db", PostgresLibrary.Parse("postgres://u:p%40ss@localhost/db").Destination);
        using var target = new LibraryTarget(connection);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        target.WriteLocation(writer);
        buffer.Position = 0;
        using var reader = new BinaryReader(buffer);
        Assert.Equal("quercusdb+pg://user:%3A%40%2F%25%3F%23@[::1]:5432/db?sslmode=prefer", reader.ReadString());
        Assert.Equal("PostgreSQL", PostgresLibrary.WithPassword(location, "").ToString());
        Assert.Throws<ArgumentException>(() => PostgresLibrary.WithPassword("postgres://host/db", "secret"));
        Assert.Throws<ArgumentException>(() => PostgresLibrary.WithPassword("postgres://host/db@name", "secret"));
    }

    /// <summary>Sanitize diagnostics before displaying connection errors.</summary>
    [Fact]
    public void ErrorsHidePasswordsAndQueryFields()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            PostgresLibrary.Parse("postgres://u:topsecret@localhost/db?project=hidden"));
        Assert.DoesNotContain("topsecret", ex.Message);
        Assert.DoesNotContain("project", ex.Message);
        Assert.DoesNotContain("hidden", ex.Message);
    }
}
