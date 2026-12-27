using Oak.Application;
using Quercus;
using Xunit;

public sealed class AssistantContextTests
{
    /// <summary>Scope remembered context grants to their service.</summary>
    [Fact]
    public void RememberGrantsOnlyForTheSameEndpoint()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            const string server = "https://example.invalid/first";
            var flags = AssistantGrants.Project | AssistantGrants.Frame | AssistantGrants.Shots |
                AssistantGrants.AnyFrame | AssistantGrants.Speech | AssistantGrants.Autonomous |
                AssistantGrants.Media | AssistantGrants.Nodes | AssistantGrants.Suggest;
            AssistantContext.Write(dir.FullName, server, flags);
            Assert.Equal(flags, AssistantContext.Read(dir.FullName, server));
            Assert.Equal(AssistantGrants.None, AssistantContext.Read(dir.FullName, "https://example.invalid/other"));
            File.WriteAllText(dir.GetFiles().Single().FullName, "512");
            Assert.Equal(AssistantGrants.None, AssistantContext.Read(dir.FullName, server));
            File.WriteAllText(dir.GetFiles().Single().FullName, "-1");
            Assert.Equal(AssistantGrants.None, AssistantContext.Read(dir.FullName, server));
        }
        finally { dir.Delete(true); }
    }

    /// <summary>Sample visible material around edit boundaries.</summary>
    [Fact]
    public void SamplesRespectCutsGapsAndMutedLayers()
    {
        // Build a clip with the requested sampling interval.
        static TimelineBlock Clip(int a, int b) => new(1, "v", new(a, 1), new(b, 1), true) { Enabled = true };
        TimelineTrack video = new(1, TrackMedia.Video, 0, [Clip(0, 2), Clip(3, 5)], false, false, false);
        var upper = video with { Blocks = [Clip(1, 2)] };
        var rate = new Rational(30, 1);
        Assert.Empty(AssistantContext.Samples([video with { Muted = true }], rate));
        Assert.Equal([15L, 45, 120], AssistantContext.Samples([video, upper], rate));
        Assert.Equal([30L, 120], AssistantContext.Samples([video, upper with { Media = TrackMedia.Audio }], rate));
        var many = video with { Blocks = Enumerable.Range(0, 20).Select(i => Clip(i, i + 1)).ToArray() };
        var frames = AssistantContext.Samples([many], rate);
        Assert.Equal(8, frames.Length);
        Assert.Equal(15, frames[0]);
        Assert.Equal(585, frames[^1]);
    }
}
