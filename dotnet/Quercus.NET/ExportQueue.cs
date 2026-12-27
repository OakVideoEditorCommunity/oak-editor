namespace Quercus;

// Enqueue only on the session's owner thread. Workers never need the dispatcher.
internal sealed class ExportQueue
{
    internal const int Limit = 8;
    private readonly Dictionary<string, Task> pending = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private Task tail = Task.CompletedTask;

    /// <summary>Queue a frozen export operation with optional start gating and cancellation.</summary>
    internal Task Enqueue(string path, Func<Action> freeze, Task? start = null, CancellationToken cancel = default)
    {
        foreach (string key in pending.Where(p => p.Value.IsCompleted).Select(p => p.Key).ToArray())
            pending.Remove(key);
        if (pending.ContainsKey(path)) throw new IOException("Output already queued");
        if (pending.Count >= Limit) throw new InvalidOperationException("Export queue full");
        var encode = freeze();
        var previous = tail;
        var work = Task.Run(async () =>
        {
            await previous.WaitAsync(cancel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            // Hold the frozen snapshot without occupying a worker thread. A
            // cancelled job still enters its encode delegate to release ownership.
            if (start != null)
                await start.WaitAsync(cancel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            encode();
        });
        // A cancelled waiter can release its snapshot immediately. Later jobs
        // must still respect all earlier encoders, even if this one finished first.
        tail = previous.IsCompleted ? work : Task.WhenAll(previous, work);
        pending.Add(path, work);
        return work;
    }
}
