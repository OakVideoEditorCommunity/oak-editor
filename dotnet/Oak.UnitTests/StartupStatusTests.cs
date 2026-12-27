using Oak.Application;
using Xunit;

public class StartupStatusTests
{
    /// <summary>Restrict startup recovery to unfinished monitored runs.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("starting\nready\n", false)]
    [InlineData("starting\n", true)]
    [InlineData("starting\nrea", true)]
    [InlineData("other", false)]
    public void OnlyArmedIncompleteStartupShowsRecovery(string input, bool interrupted) =>
        Assert.Equal(interrupted, StartupStatus.Interrupted(new StringReader(input)));

    /// <summary>Prevent recovery loops in helper and safe launches.</summary>
    [Theory]
    [InlineData("--safe-mode")]
    [InlineData("--no-ofx")]
    [InlineData("--probe-ofx")]
    [InlineData("--startup-monitor")]
    [InlineData("--library-add")]
    [InlineData("--sqlite-location")]
    [InlineData("--smoke")]
    public void HelpersAndSafeModeCannotRecurse(string mode)
    {
        Assert.False(StartupStatus.Monitor([mode]));
        Assert.True(StartupStatus.Monitor([]));
        Assert.True(StartupStatus.Monitor(["--ofx-worker", "--open-project"]));
    }
}
