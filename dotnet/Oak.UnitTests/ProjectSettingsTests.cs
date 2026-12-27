using Quercus;
using Xunit;

public class ProjectSettingsTests
{
    private readonly ProjectSettings defaults = new("acescg", "srgb", "srgb", "", 0, "");

    /// <summary>Surface unsupported project configurations explicitly.</summary>
    [Fact]
    public void RejectsUnsupportedConfigWithoutFallback()
    {
        defaults.Validate();
        foreach (var bad in new[] { defaults with { Working = "" }, defaults with { Working = "legacy" },
            defaults with { Working = "srgb" }, defaults with { Working = "srgb_legacy" }, defaults with { Gamut = "invalid" },
            defaults with { Transfer = "log" }, defaults with { CacheMode = -1 }, defaults with { CacheMode = 3 },
            defaults with { CachePath = "unused" }, defaults with { CacheMode = 2, CachePath = "relative" },
            defaults with { Config = "relative" }, defaults with { Config = Path.GetTempPath() },
            defaults with { CacheMode = 2, CachePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()) } })
            Assert.Throws<ArgumentException>(bad.Validate);
    }

    /// <summary>Preserve supported delivery settings and user cache locations.</summary>
    [Fact]
    public void SupportsDeliveryCombinationsAndCustomCache()
    {
        foreach (string gamut in new[] { "srgb", "displayp3", "bt2020" })
        foreach (string transfer in new[] { "srgb", "gamma22", "pq", "hlg" })
            new ProjectSettings("acescg", gamut, transfer, "", 2, Path.GetTempPath()).Validate();
    }
}
