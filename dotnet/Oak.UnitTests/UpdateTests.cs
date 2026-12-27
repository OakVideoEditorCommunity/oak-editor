using Oak.Application;
using System.Net;
using System.Reflection;
using Xunit;

public sealed class UpdateTests
{
    /// <summary>Order release versions for update selection.</summary>
    [Theory]
    // Stable users never see pre-releases; pre-release users see newer
    // pre-releases and stables.
    [InlineData("0.6.0-beta-rc2", "0.6.0", false)]
    [InlineData("0.6.0-beta-rc10", "0.6.0", false)]
    [InlineData("0.6.0-beta-rc2", "0.6.0-beta-rc1", true)]
    [InlineData("0.6.0-beta-rc10", "0.6.0-beta-rc2", true)]
    [InlineData("0.6.0-beta-rc10", "0.6.0-beta-rc9", true)]
    [InlineData("0.6.0", "0.6.0-beta-rc1", true)]
    [InlineData("0.6.1-beta-rc1", "0.6.0-beta-rc1", true)]
    [InlineData("0.5.9", "0.6.0-beta-rc1", false)]
    // '-' and '.' separate identifiers identically ("beta.rc2" = "beta-rc2").
    [InlineData("0.6.0-beta.rc2", "0.6.0-beta-rc1", true)]
    [InlineData("0.6.0-beta-rc2", "0.6.0-beta.rc1", true)]
    [InlineData("0.6.0-beta.rc2", "0.6.0-beta-rc2", false)]
    // Fewer identifiers sort first ("beta" < "beta-rc1").
    [InlineData("0.6.0-beta", "0.6.0-beta-rc1", false)]
    // Numeric core rules: missing parts read as 0, build metadata ignored.
    [InlineData("  V2.3  ", "2.2.9", true)]
    [InlineData("v1", "1.0.0", false)]
    [InlineData("1.10.1+build", "1.9.1", true)]
    [InlineData("1.2.2", "1.2.3", false)]
    // Invalid versions never prompt.
    [InlineData("0.7.0-rc1", "0.6.0", false)]
    [InlineData("0.7.0-bad label", "0.6.0-beta-rc1", false)]
    [InlineData("0.7.0-rc..2", "0.6.0-beta-rc1", false)]
    [InlineData("nightly", "stable", false)]
    [InlineData("vnightly", "nightly", false)]
    [InlineData("1.2.3.4", "1.2.3", false)]
    [InlineData("1", "vdev", false)]
    [InlineData("1.2.3-", "1.2.3-rc1", false)]
    public void NewerOrdersReleases(string remote, string current, bool expected) =>
        Assert.Equal(expected, UpdateCheck.Newer(remote, current));

    /// <summary>Remove build metadata from the installed version.</summary>
    [Fact]
    public void CurrentUsesInformationalVersionWithoutBuildMetadata()
    {
        var informational = typeof(UpdateCheck).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var expected = informational.Contains('+') ? informational[..informational.IndexOf('+')] : informational;
        Assert.Equal(expected.Trim(), UpdateCheck.Current);
        Assert.DoesNotContain('+', UpdateCheck.Current);
    }

    /// <summary>Handle release channels with no candidate.</summary>
    [Fact]
    public async Task ChannelSelectionAndEmptyRelease()
    {
        const string latest = "https://www.oakvideoeditor.org/api/v1/update/latest";
        Assert.Equal(latest, UpdateCheck.EndpointFor("0.6.0+build-1"));
        Assert.Equal(latest + "?channel=preview", UpdateCheck.EndpointFor("0.6.0-beta-rc1"));
        var log = new List<string>();
        using var client = new HttpClient(new Stub("", HttpStatusCode.NoContent));
        Assert.Null(await UpdateCheck.Fetch(client, true, default, log.Add));
        Assert.Contains("204", Assert.Single(log));
    }

    private sealed class Stub(string body, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls;
        /// <summary>Serve a simulated update response.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(UpdateCheck.Endpoint, request.RequestUri!.AbsoluteUri);
            token.ThrowIfCancellationRequested();
            if (body == "offline") throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    /// <summary>Avoid network traffic when checks are disabled.</summary>
    [Fact]
    public async Task NoContactWhenDisabled()
    {
        var handler = new Stub("offline");
        using var client = new HttpClient(handler);
        Assert.Null(await UpdateCheck.Fetch(client, false, default));
        Assert.Equal(0, handler.Calls);
        Assert.Null(await UpdateCheck.Fetch(client, true, new(true)));
        using var failure = new HttpClient(new Stub("{}", HttpStatusCode.BadGateway));
        Assert.Null(await UpdateCheck.Fetch(failure, true, default));
    }

    /// <summary>Ignore unusable and outdated release records.</summary>
    [Theory]
    [InlineData("offline")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"version":null}""")]
    [InlineData("""{"version":" "}""")]
    [InlineData("""{"version":"0.0.1"}""")]
    [InlineData("""{"version":"99","notes":42}""")]
    [InlineData("""{"version":"99","is_prerelease":"yes"}""")]
    public async Task IgnoreBadOrOldResponses(string body)
    {
        using var client = new HttpClient(new Stub(body));
        Assert.Null(await UpdateCheck.Fetch(client, true, default));
    }

    /// <summary>Keep release messages free of active markup.</summary>
    [Fact]
    public async Task OnlyDisplaysPlainText()
    {
        using var client = new HttpClient(new Stub("""{"version":"v99","notes":" **新版本** ","download_url":"file:///unexpected"}"""));
        Assert.Equal(new ReleaseNotice("v99", "**新版本**"), await UpdateCheck.Fetch(client, true, default));
        using var flagged = new HttpClient(new Stub("""{"version":"99","is_prerelease":true}"""));
        Assert.Equal(UpdateCheck.Current.Contains('-') ? new ReleaseNotice("99", "") : null,
            await UpdateCheck.Fetch(flagged, true, default));
        using var bare = new HttpClient(new Stub("""{"version":"99"}"""));
        Assert.Equal(new ReleaseNotice("99", ""), await UpdateCheck.Fetch(bare, true, default));
        Assert.Equal("https://www.oakvideoeditor.org/download", UpdateCheck.Downloads);
    }

    /// <summary>Record version decisions and failure reasons.</summary>
    [Fact]
    public async Task DiagnosticsReportFailuresAndVersions()
    {
        var log = new List<string>();
        using (var offline = new HttpClient(new Stub("offline")))
            Assert.Null(await UpdateCheck.Fetch(offline, true, default, log.Add));
        using (var gateway = new HttpClient(new Stub("x", HttpStatusCode.BadGateway)))
            Assert.Null(await UpdateCheck.Fetch(gateway, true, default, log.Add));
        using (var malformed = new HttpClient(new Stub("{")))
            Assert.Null(await UpdateCheck.Fetch(malformed, true, default, log.Add));
        using (var older = new HttpClient(new Stub("""{"version":"0.0.1"}""")))
            Assert.Null(await UpdateCheck.Fetch(older, true, default, log.Add));
        using (var newer = new HttpClient(new Stub("""{"version":"v99","notes":"n"}""")))
            Assert.Equal(new ReleaseNotice("v99", "n"), await UpdateCheck.Fetch(newer, true, default, log.Add));
        // Cancellation stays silent.
        using var canceled = new HttpClient(new Stub("offline"));
        Assert.Null(await UpdateCheck.Fetch(canceled, true, new(true), log.Add));
        Assert.Equal(5, log.Count);
        Assert.Contains(log, line => line.Contains("HttpRequestException", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("502", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("0.0.1", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("update available: v99", StringComparison.Ordinal));
    }

    /// <summary>Keep server payloads out of update diagnostics.</summary>
    [Fact]
    public async Task DiagnosticsNeverLeakResponseBodies()
    {
        var log = new List<string>();
        using var client = new HttpClient(new Stub("""{"version":"0.0.1","token":"do-not-log"}"""));
        Assert.Null(await UpdateCheck.Fetch(client, true, default, log.Add));
        Assert.Contains(log, line => line.Contains("0.0.1", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => line.Contains("do-not-log", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => line.Contains("token", StringComparison.Ordinal));
    }
}
