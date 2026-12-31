using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Oak.Application;

public sealed record ReleaseNotice(string Version, string Notes);

/// <summary>The startup update check against <see cref="Endpoint"/>, the
/// counterpart of <c>crates/oak-app/src/update.rs</c>. A release response
/// never chooses the URL opened by the Downloads button, invalid versions
/// never prompt, and <c>diagnostic</c> never receives response bodies.
/// Ordering: numeric core first; at the same core a stable release outranks
/// any pre-release (stable users never see pre-release prompts) while two
/// pre-release labels compare identifier by identifier with embedded numbers
/// ordered naturally ("rc2" &lt; "rc10", '-' and '.' both separate).</summary>
public static class UpdateCheck
{
    /// <summary>Ignore tag prefixes and build metadata when matching a skipped release.</summary>
    public static bool ShouldNotify(EditorPreferences preferences, string version) =>
        preferences.CheckUpdates && ParseVersion(version) is { } candidate &&
        candidate != ParseVersion(preferences.SkippedUpdate);

    private const string Latest = "https://www.oakvideoeditor.org/api/v1/update/latest";
    public static string Endpoint => EndpointFor(Current);
    /// <summary>Choose an update channel from the installed version.</summary>
    internal static string EndpointFor(string version) =>
        ParseVersion(version)?.Prerelease == null ? Latest : Latest + "?channel=preview";
    public const string Downloads = "https://www.oakvideoeditor.org/download";

    /// <summary>The running build: the assembly InformationalVersion without
    /// build metadata (e.g. "0.7.0-rc1").</summary>
    public static string Current => CurrentValue;

    private static readonly string CurrentValue = ReadCurrent();

    /// <summary>Read assembly version metadata for comparison.</summary>
    private static string ReadCurrent()
    {
        var informational = typeof(UpdateCheck).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
            return typeof(UpdateCheck).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        int build = informational.IndexOf('+');
        return (build < 0 ? informational : informational[..build]).Trim();
    }

    /// <summary>A parsed release version: a numeric core plus an optional
    /// pre-release label. Build metadata is dropped, not stored.</summary>
    private readonly record struct ReleaseVersion(ulong Major, ulong Minor, ulong Patch, string? Prerelease);

    /// <summary>Parses "v1.2.3-rc.1+build" style strings; missing minor or
    /// patch read as 0, anything else unparsable yields null.</summary>
    private static ReleaseVersion? ParseVersion(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length is 0 or > 128 ||
            trimmed.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '+'))) return null;
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V')) trimmed = trimmed[1..];
        int build = trimmed.IndexOf('+');
        if (build >= 0)
        {
            var metadata = trimmed[(build + 1)..];
            if (metadata.Contains('+') || metadata.Split('.').Any(string.IsNullOrEmpty)) return null;
            trimmed = trimmed[..build];
        }
        string? prerelease = null;
        int dash = trimmed.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = trimmed[(dash + 1)..];
            if (prerelease.Split(PrereleaseSeparators).Any(string.IsNullOrEmpty)) return null;
            trimmed = trimmed[..dash];
        }
        var parts = trimmed.Split('.');
        if (parts.Length > 3) return null;
        Span<ulong> core = [0, 0, 0];
        for (int i = 0; i < parts.Length; i++)
            if (!ulong.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out core[i]))
                return null;
        return new(core[0], core[1], core[2], prerelease);
    }

    /// <summary>Whether <paramref name="remote"/> names a release newer than
    /// <paramref name="current"/>; an unparsable version on either side means
    /// no prompt.</summary>
    public static bool Newer(string remote, string current) =>
        ParseVersion(remote) is { } left && ParseVersion(current) is { } right &&
        (right.Prerelease != null || left.Prerelease == null) && Compare(left, right) > 0;

    /// <summary>Compare numeric release components before prerelease identifiers.</summary>
    private static int Compare(ReleaseVersion left, ReleaseVersion right)
    {
        int core = left.Major.CompareTo(right.Major);
        if (core == 0) core = left.Minor.CompareTo(right.Minor);
        if (core == 0) core = left.Patch.CompareTo(right.Patch);
        if (core != 0) return core;
        return (left.Prerelease, right.Prerelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            (string a, string b) => ComparePrerelease(a, b),
        };
    }

    private static readonly char[] PrereleaseSeparators = ['-', '.'];

    /// <summary>Compares pre-release labels identifier by identifier; fewer
    /// identifiers sort first ("beta" &lt; "beta-rc2"), like SemVer precedence.</summary>
    private static int ComparePrerelease(string left, string right)
    {
        var a = left.Split(PrereleaseSeparators, StringSplitOptions.RemoveEmptyEntries);
        var b = right.Split(PrereleaseSeparators, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            int order = CompareToken(a[i], b[i]);
            if (order != 0) return order;
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <summary>Natural token order: letters compare ordinally, digit runs
    /// numerically ("2" &lt; "10"), digits before letters.</summary>
    private static int CompareToken(string left, string right)
    {
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.IsAsciiDigit(left[i]) && char.IsAsciiDigit(right[j]))
            {
                int endLeft = i;
                while (endLeft < left.Length && char.IsAsciiDigit(left[endLeft])) endLeft++;
                int endRight = j;
                while (endRight < right.Length && char.IsAsciiDigit(right[endRight])) endRight++;
                int order = CompareRuns(left.AsSpan(i, endLeft - i), right.AsSpan(j, endRight - j));
                if (order != 0) return order;
                i = endLeft;
                j = endRight;
            }
            else
            {
                int order = char.IsAsciiDigit(left[i]) ? -1 : char.IsAsciiDigit(right[j]) ? 1 : left[i].CompareTo(right[j]);
                if (order != 0) return order;
                i++;
                j++;
            }
        }
        return (left.Length - i).CompareTo(right.Length - j);
    }

    /// <summary>Numeric comparison of two digit runs; leading zeros are
    /// ignored and equal-length runs compare ordinally, which cannot overflow.</summary>
    private static int CompareRuns(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        var a = left.TrimStart('0');
        var b = right.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.CompareTo(b, StringComparison.Ordinal);
    }


    /// <summary>GETs <see cref="Endpoint"/> and, when the
    /// remote version is newer, returns the notice to show. Failures return
    /// null; <paramref name="diagnostic"/> receives one line per outcome —
    /// status codes, network/parse errors, remote versions — never response
    /// bodies, and cancellation stays silent.</summary>
    public static async Task<ReleaseNotice?> Fetch(HttpClient client, bool enabled, CancellationToken token,
        Action<string>? diagnostic = null)
    {
        if (!enabled) return null;
        try
        {
            using var response = await client.GetAsync(Endpoint, token).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                diagnostic?.Invoke("HTTP 204, no release available");
                return null;
            }
            if (!response.IsSuccessStatusCode)
            {
                diagnostic?.Invoke($"update check failed: HTTP {(int)response.StatusCode}");
                return null;
            }
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var tag) ||
                tag.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tag.GetString()))
            {
                diagnostic?.Invoke("update check failed: response carries no version");
                return null;
            }
            string version = tag.GetString()!.Trim();
            string notes = "";
            if (root.TryGetProperty("notes", out var text))
            {
                if (text.ValueKind == JsonValueKind.String) notes = text.GetString()!.Trim();
                else if (text.ValueKind != JsonValueKind.Null)
                {
                    diagnostic?.Invoke("update check failed: unexpected notes field");
                    return null;
                }
            }
            // Either a suffix or a positive flag keeps a release off the stable channel.
            if (root.TryGetProperty("is_prerelease", out var flagged) &&
                flagged.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
            {
                diagnostic?.Invoke("update check failed: unexpected is_prerelease field");
                return null;
            }
            if (ParseVersion(version) is not { } remote)
            {
                diagnostic?.Invoke("Invalid remote version");
                return null;
            }
            if (ParseVersion(Current)?.Prerelease == null &&
                (remote.Prerelease != null || flagged.ValueKind == JsonValueKind.True))
            {
                diagnostic?.Invoke($"Skipping prerelease {version} on stable channel");
                return null;
            }
            if (!Newer(version, Current))
            {
                diagnostic?.Invoke($"update check: {version} is not newer than {Current}");
                return null;
            }
            diagnostic?.Invoke($"update check: update available: {version}");
            return new(version, notes);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            if (!token.IsCancellationRequested)
                diagnostic?.Invoke(error is OperationCanceledException
                    ? "update check timed out" : $"update check failed: {error.GetType().Name}");
            return null;
        }
    }
}
