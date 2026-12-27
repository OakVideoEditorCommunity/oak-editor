using Oak.Application;
using Xunit;

public sealed class GenerationDestinationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "oak-generation-destination-" + Guid.NewGuid().ToString("N"));
    private readonly OakPaths paths;
    private readonly string fallback;

    /// <summary>Isolate project destination settings.</summary>
    public GenerationDestinationTests()
    {
        paths = new(root, Path.Combine(root, "config"), Path.Combine(root, "data"),
            Path.Combine(root, "state"), Path.Combine(root, "cache"), Path.Combine(root, "preview"));
        fallback = Path.Combine(root, "default-generated");
    }

    /// <summary>Remove the test destination store.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Create a destination resolver for the fixture.</summary>
    private GenerationDestination Destination(string project) => new(paths, project, fallback);

    /// <summary>Share one folder across media types for each project identity.</summary>
    [Fact]
    public void RestoresOneSharedDirectoryPerStableProjectIncludingUnnamedSessions()
    {
        string firstProject = "file:" + Path.Combine(root, "first.ove");
        string secondProject = "file:" + Path.Combine(root, "second.ove");
        string firstUnnamed = "session:" + Guid.NewGuid();
        string secondUnnamed = "session:" + Guid.NewGuid();
        string selected = Path.Combine(root, "shared-media");

        Destination(firstProject).Set(selected);

        Assert.Equal(selected, Destination(firstProject).Get());
        Assert.Null(Destination(secondProject).Get());

        Destination(firstUnnamed).Set(Path.Combine(root, "first-unnamed"));
        Destination(secondUnnamed).Set(Path.Combine(root, "second-unnamed"));
        Assert.Equal(Path.Combine(root, "first-unnamed"), Destination(firstUnnamed).Get());
        Assert.Equal(Path.Combine(root, "second-unnamed"), Destination(secondUnnamed).Get());
        Assert.Equal(selected, Destination(firstProject).Get());
    }

    /// <summary>Serialize concurrent first-use prompts.</summary>
    [Fact]
    public async Task ConcurrentFirstGenerationPromptsOnceAcrossImageAndVideoDestinations()
    {
        const string project = "library:fixture\nproject-id";
        var image = Destination(project);
        var video = Destination(project);
        string selected = Path.Combine(root, "concurrent-media");
        int prompts = 0;

        var calls = Enumerable.Range(0, 16).Select(index => (index % 2 == 0 ? image : video).ResolveAsync(true,
            async _ =>
            {
                Interlocked.Increment(ref prompts);
                await Task.Delay(20);
                return selected;
            })).ToArray();
        string?[] resolved = await Task.WhenAll(calls);

        Assert.Equal(1, prompts);
        Assert.All(resolved, directory => Assert.Equal(selected, directory));
        Assert.Equal(selected, Destination(project).Get());
    }

    /// <summary>Preserve all project settings during concurrent writes.</summary>
    [Fact]
    public async Task ConcurrentProjectUpdatesAllSurviveReopen()
    {
        var projects = Enumerable.Range(0, 24).Select(index => $"session:project-{index}").ToArray();
        await Task.WhenAll(projects.Select((project, index) => Task.Run(() =>
            Destination(project).Set(Path.Combine(root, "media-" + index)))));

        for (int index = 0; index < projects.Length; index++)
            Assert.Equal(Path.Combine(root, "media-" + index), Destination(projects[index]).Get());
        Assert.Single(Directory.GetFiles(paths.Config));
    }

    /// <summary>Allow another selection after cancellation.</summary>
    [Fact]
    public async Task CancelledSelectionDoesNotSaveAndCanBeRetried()
    {
        var destination = Destination("session:cancelled");
        int prompts = 0;
        // Simulate the directory picker.
        string? Select()
        {
            prompts++;
            return null;
        }

        Assert.Null(await destination.ResolveAsync(true, _ => Task.FromResult(Select())));
        Assert.Null(destination.Get());
        Assert.Equal(1, prompts);

        string selected = Path.Combine(root, "after-cancel");
        Assert.Equal(selected, await destination.ResolveAsync(true,
            _ => Task.FromResult<string?>(selected)));
        Assert.Equal(selected, destination.Get());
        Assert.Equal(selected, await destination.ResolveAsync(true,
            _ => throw new InvalidOperationException("Saved generation must not prompt")));
    }

    /// <summary>Keep automatic fallback separate from user preferences.</summary>
    [Fact]
    public async Task DefaultDestinationSkipsSelectionAndIsNotPersisted()
    {
        var destination = Destination("session:yolo-default");
        int prompts = 0;

        string? resolved = await destination.ResolveAsync(false, _ =>
        {
            prompts++;
            return Task.FromResult<string?>(null);
        });

        Assert.Equal(Path.GetFullPath(fallback), resolved);
        Assert.Equal(0, prompts);
        Assert.Null(destination.Get());
        Assert.Equal(Path.GetFullPath(fallback), await destination.ResolveAsync(false,
            _ => throw new InvalidOperationException("Default generation must not prompt")));
    }
}
