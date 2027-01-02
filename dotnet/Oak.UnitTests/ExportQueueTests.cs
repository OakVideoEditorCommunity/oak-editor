using Quercus;
using Xunit;

public sealed class ExportQueueTests
{
    [Fact]
    public async Task FailedReplacementPreservesOriginalSnapshot()
    {
        var queue = new ExportQueue();
        using var owner = new CancellationTokenSource();
        using var next = new CancellationTokenSource();
        var gate = new ExportStartGate(owner);
        var replacement = new ExportStartGate(next, gate);
        bool ran = false;
        var work = queue.Enqueue("a", () => () => ran = true, gate.Task, owner.Token);
        Assert.Throws<IOException>(() => { _ = queue.Enqueue("a", () => throw new IOException(), replacement.Task, next.Token); });
        Assert.False(owner.IsCancellationRequested);
        gate.TrySetResult();
        await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(ran);
    }

    [Fact]
    public async Task OwnerCanReleaseFrozenJobsInReverseOrder()
    {
        var queue = new ExportQueue();
        var a = new ExportStartGate();
        var b = new ExportStartGate();
        var order = new List<int>();
        var first = queue.Enqueue("first", () => () => order.Add(1), a.Task);
        var second = queue.Enqueue("second", () => () => order.Add(2), b.Task);
        b.TrySetResult();
        try { await second.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { a.TrySetResult(); }
        await first;
        Assert.Equal(new[] { 2, 1 }, order);
    }

    /// <summary>Preserve submission order and snapshot isolation across failures.</summary>
    [Fact]
    public async Task FreezesImmediatelyAndRunsInOrderDespiteFailureAndCancellation()
    {
        var queue = new ExportQueue();
        using var gate = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var log = new List<int>();
        int value = 12;
        var first = queue.Enqueue("a", () => () =>
        {
            if (!gate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            log.Add(1);
            throw new IOException();
        });
        var second = queue.Enqueue("b", () => () =>
        {
            log.Add(2);
            stop.Token.ThrowIfCancellationRequested();
        });
        var last = queue.Enqueue("c", () =>
        {
            int snapshot = value;
            return () => log.Add(snapshot);
        });
        value = 33;
        stop.Cancel();
        gate.Set();
        await Assert.ThrowsAsync<IOException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await last;
        Assert.True(second.IsCanceled);
        Assert.Equal([1, 2, 12], log);
        await queue.Enqueue("b", () => () => log.Add(4));
        Assert.Equal(4, log.Last());
    }

    [Fact]
    public async Task ImmediateExportBypassesUnreleasedSnapshots()
    {
        var queue = new ExportQueue();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = queue.Enqueue("held", () => () => { }, gate.Task);
        try
        {
            await queue.Enqueue("now", () => () => { }, Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(held.IsCompleted);
        }
        finally { gate.TrySetResult(); }
        await held;
    }

    /// <summary>Bound queued snapshots and reserve destinations.</summary>
    [Fact]
    public async Task ReservesPathsAndLimitsSnapshots()
    {
        var queue = new ExportQueue();
        using var gate = new ManualResetEventSlim();
        int frozen = 0;
        // Capture the fixture revision for later execution.
        Action Freeze()
        {
            frozen++;
            return () =>
            {
                if (!gate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            };
        }
        var jobs = new List<Task>();
        try
        {
            await Assert.ThrowsAsync<FormatException>(() => queue.Enqueue("0", () => throw new FormatException()));
            jobs.Add(queue.Enqueue("0", Freeze));
            await Assert.ThrowsAsync<IOException>(() => queue.Enqueue("0", Freeze));
            for (int i = 1; i < ExportQueue.Limit; i++) jobs.Add(queue.Enqueue(i.ToString(), Freeze));
            await Assert.ThrowsAsync<InvalidOperationException>(() => queue.Enqueue("excess", Freeze));
            Assert.Equal(ExportQueue.Limit, frozen);
        }
        finally { gate.Set(); }
        await Task.WhenAll(jobs);
        await queue.Enqueue("excess", Freeze);
    }

    /// <summary>Release held resources on cancellation before start.</summary>
    [Fact]
    public async Task HeldSnapshotWaitsForStartAndCancellationReleasesIt()
    {
        var queue = new ExportQueue();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        bool released = false;
        var pending = queue.Enqueue("held", () => () =>
        {
            released = true;
            stop.Token.ThrowIfCancellationRequested();
        }, start.Task, stop.Token);
        Assert.False(pending.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(released);
        Assert.False(start.Task.IsCompleted);
        int value = 1;
        int output = 0;
        var next = queue.Enqueue("held", () =>
        {
            int snapshot = value;
            return () => output = snapshot;
        }, start.Task);
        value = 2;
        Assert.False(next.IsCompleted);
        start.SetResult();
        await next.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, output);
    }

    /// <summary>Preserve queue order when a later job is cancelled.</summary>
    [Fact]
    public async Task CancelBehindHeldJobDoesNotReleaseLaterEncoders()
    {
        var queue = new ExportQueue();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.Enqueue("first", () => () => { }, gate.Task);
        using var stop = new CancellationTokenSource();
        var second = queue.Enqueue("second", () => stop.Token.ThrowIfCancellationRequested, null, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromSeconds(5)));
        var last = queue.Enqueue("last", () => () => Assert.True(first.IsCompletedSuccessfully));
        Assert.False(first.IsCompleted);
        gate.SetResult();
        await last.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
