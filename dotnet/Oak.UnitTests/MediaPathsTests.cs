using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public sealed class MediaPathsTests
{
    /// <summary>Construct absolute platform paths for the fixture.</summary>
    private static string Rooted(string path) => Path.Combine(Path.GetPathRoot(Environment.CurrentDirectory)!, path);

    /// <summary>Prefer the longest complete directory mapping in both directions.</summary>
    [Fact]
    public void MappingRoundTripUsesLongestPrefixAndWholeDirectories()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        string file = Path.Combine(directory, "mappings.json");
        string previous = Environment.GetEnvironmentVariable("OAK_PATH_MAPPINGS");
        string media = Rooted("media");
        string local = Rooted("local");
        string other = Rooted("other");
        string team = Path.Combine(media, "team");
        string final = Rooted("final");
        try
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", file);
            MediaPaths.Save([
                new MediaPathMapping(media, local),
                new MediaPathMapping(team, other),
            ]);
            Assert.Equal(Path.Combine(other, "shot.mov"), MediaPaths.Resolve(Path.Combine(team, "shot.mov")));
            Assert.Equal(Path.Combine(local, "shot.mov"), MediaPaths.Resolve(Path.Combine(media, "shot.mov")));
            Assert.Equal(Path.Combine(local, "teamwork", "shot.mov"), MediaPaths.Resolve(Path.Combine(media, "teamwork", "shot.mov")));
            MediaPaths.Add(new MediaPathMapping(team, final));
            Assert.Equal(Path.Combine(final, "shot.mov"), MediaPaths.Resolve(Path.Combine(team, "shot.mov")));
            Assert.Equal(2, MediaPaths.Load().Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", previous);
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Avoid splitting a folder name at a common prefix.</summary>
    [Fact]
    public void CommonRootStopsAtDirectoryBoundaries()
    {
        string media = Rooted("media");
        string team = Path.Combine(media, "team");
        Assert.Equal(team, MediaPaths.CommonRoot([
            Path.Combine(team, "a.mov"), Path.Combine(team, "b.mov"), Path.Combine(team, "nested", "c.mov"),
        ]));
        Assert.Equal(media, MediaPaths.CommonRoot([
            Path.Combine(team, "a.mov"), Path.Combine(media, "other", "b.mov"),
        ]));
        Assert.Equal("", MediaPaths.CommonRoot([]));
    }

    [Fact]
    public void RelocationModeMatchesStorageLifecycle()
    {
        string saved = Rooted("project.ove");
        Assert.Equal(MediaRelocationMode.PathMapping, MediaPaths.RelocationMode(hasWriterLease: true, remoteLibrary: true, savedPath: null));
        Assert.Equal(MediaRelocationMode.PathMapping, MediaPaths.RelocationMode(hasWriterLease: true, remoteLibrary: true, savedPath: saved));
        Assert.Equal(MediaRelocationMode.LibraryCommit, MediaPaths.RelocationMode(hasWriterLease: true, remoteLibrary: false, savedPath: null));
        Assert.Equal(MediaRelocationMode.SaveCopy, MediaPaths.RelocationMode(hasWriterLease: false, remoteLibrary: false, savedPath: saved));
        Assert.Equal(MediaRelocationMode.SaveCopy, MediaPaths.RelocationMode(hasWriterLease: false, remoteLibrary: true, savedPath: saved));
        Assert.Equal(MediaRelocationMode.WorkingCopyOnly, MediaPaths.RelocationMode(hasWriterLease: false, remoteLibrary: false, savedPath: null));
        Assert.Equal(MediaRelocationMode.WorkingCopyOnly, MediaPaths.RelocationMode(hasWriterLease: false, remoteLibrary: false, savedPath: "   "));
        Assert.Equal(MediaRelocationMode.WorkingCopyOnly, MediaPaths.RelocationMode(hasWriterLease: false, remoteLibrary: true, savedPath: null));
    }

    [Fact]
    public void MappingValidationRejectsNonAbsolutePaths()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        string file = Path.Combine(directory, "mappings.json");
        string? previous = Environment.GetEnvironmentVariable("OAK_PATH_MAPPINGS");
        try
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", file);
            Assert.Throws<ArgumentException>(() => MediaPaths.Add(new MediaPathMapping("relative/media", Rooted("local"))));
            Assert.Throws<ArgumentException>(() => MediaPaths.Add(new MediaPathMapping(Rooted("media"), "relative/local")));
            Assert.False(File.Exists(file));
        }
        finally
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", previous);
            Directory.Delete(directory, true);
        }
    }
}
