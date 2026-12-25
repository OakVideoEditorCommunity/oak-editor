using Oak.Application;
using Xunit;

public class ParameterPreviewTests
{
    [Fact]
    public async Task KeepsLatestWhileRenderingAndRechecksReplacement()
    {
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        var seen = new List<string>();
        var ready = new TaskCompletionSource();
        Task pending = Task.CompletedTask;
        var queue = new ParameterPreview(() => pending, value =>
        {
            seen.Add(value);
            if (value == "3") ready.SetResult();
        });
        queue.Update("1");
        pending = first.Task;
        queue.Update("2");
        pending = second.Task;
        first.SetCanceled();
        queue.Update("3");
        Assert.Equal(["1"], seen);
        second.SetResult();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(["1", "3"], seen);
        Assert.Null(queue.Close(true));
    }

    [Theory]
    [InlineData(true, "3")]
    [InlineData(false, null)]
    public void ReleaseOrCancelStopsDeferredWrites(bool commit, string? expected)
    {
        var render = new TaskCompletionSource();
        var seen = new List<string>();
        var queue = new ParameterPreview(() => render.Task, seen.Add);
        queue.Update("2");
        queue.Update("3");
        Assert.Equal(expected, queue.Close(commit));
        render.SetResult();
        queue.Update("4");
        Assert.Empty(seen);
        Assert.Null(queue.Close(true));
    }
}
