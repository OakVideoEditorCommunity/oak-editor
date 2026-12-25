using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public sealed class MediaPathsTests
{
    [Fact]
    public void MappingRoundTripUsesLongestPrefixAndWholeDirectories()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        string file = Path.Combine(directory, "mappings.json");
        string previous = Environment.GetEnvironmentVariable("OAK_PATH_MAPPINGS");
        string A(params string[] parts) => Path.Combine([directory, .. parts]);
        try
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", file);
            MediaPaths.Save([
                new MediaPathMapping(A("media"), A("local")),
                new MediaPathMapping(A("media", "team"), A("other")),
            ]);
            Assert.Equal(A("other", "shot.mov"), MediaPaths.Resolve(A("media", "team", "shot.mov")));
            Assert.Equal(A("local", "shot.mov"), MediaPaths.Resolve(A("media", "shot.mov")));
            Assert.Equal(A("local", "teamwork", "shot.mov"), MediaPaths.Resolve(A("media", "teamwork", "shot.mov")));
            MediaPaths.Add(new MediaPathMapping(A("media", "team"), A("final")));
            Assert.Equal(A("final", "shot.mov"), MediaPaths.Resolve(A("media", "team", "shot.mov")));
            Assert.Equal(2, MediaPaths.Load().Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", previous);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CommonRootStopsAtDirectoryBoundaries()
    {
        string directory = Path.GetPathRoot(Path.GetTempPath())!;
        string A(params string[] parts) => Path.Combine([directory, .. parts]);
        Assert.Equal(A("media", "team"), MediaPaths.CommonRoot([
            A("media", "team", "a.mov"), A("media", "team", "b.mov"), A("media", "team", "nested", "c.mov"),
        ]));
        Assert.Equal(A("media"), MediaPaths.CommonRoot([
            A("media", "team", "a.mov"), A("media", "other", "b.mov"),
        ]));
        Assert.Equal("", MediaPaths.CommonRoot([]));
    }
}
