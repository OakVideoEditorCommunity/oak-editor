using Oak.Application;
using Xunit;

public class PresentationRetryTests
{
    /// <summary>Retry the latest viewport once after queue saturation.</summary>
    [Fact]
    public void CoalescesFullQueueAndRedrawsLatestViewportWhilePaused()
    {
        var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var shown = new List<int>();
        int frame = 1;
        using var retry = new PresentationRetry(queue.Enqueue, () => shown.Add(frame));
        Parallel.For(0, 32, _ => retry.Defer());
        Assert.Single(queue);
        frame = 2;
        Assert.True(queue.TryDequeue(out var run));
        run();
        retry.Defer();
        Assert.True(queue.TryDequeue(out run));
        run();
        Assert.Equal(new[] { 2, 2 }, shown);
    }

    /// <summary>Discard deferred draws when the presenter detaches.</summary>
    [Fact]
    public void DisconnectDropsPendingRetry()
    {
        var queue = new Queue<Action>();
        var retry = new PresentationRetry(queue.Enqueue, () => throw new Exception("Disposed surface"));
        retry.Defer();
        retry.Dispose();
        queue.Dequeue()();
        retry.Defer();
        Assert.Empty(queue);
    }
}
