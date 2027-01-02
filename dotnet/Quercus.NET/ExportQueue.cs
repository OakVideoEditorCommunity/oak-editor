namespace Quercus;

// Enqueue only on the session's owner thread. Workers never need the dispatcher.
/// <summary>Owner-scheduled snapshots can be released in a different order from submission.
/// Release one at a time. The session still serializes access to the encoder.</summary>
public sealed class ExportStartGate
{
    private readonly TaskCompletionSource source;
    public ExportStartGate() => source = new(this, TaskCreationOptions.RunContinuationsAsynchronously);
    internal CancellationTokenSource? Owner { get; }
    internal ExportStartGate? Previous { get; set; }

    /// <summary>Optionally supersede a parked snapshot only after the replacement freezes successfully.</summary>
    public ExportStartGate(CancellationTokenSource owner, ExportStartGate? previous = null) : this()
    {
        Owner = owner;
        Previous = previous;
    }
    public Task Task => source.Task;
    public bool TrySetResult() => source.TrySetResult();
}

internal sealed class ExportQueue
{
    internal const int Limit = 8;
    private readonly Dictionary<string, Task> pending = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<Task,Task> gates = [];
    private readonly SemaphoreSlim encoder = new(1,1);

    /// <summary>Queue a frozen export operation with optional start gating and cancellation.</summary>
    internal Task Enqueue(string path, Func<Action> freeze, Task? start = null, CancellationToken cancel = default)
    {
        foreach (string key in pending.Where(p => p.Value.IsCompleted).Select(p => p.Key).ToArray())
        {
            gates.Remove(pending[key]);
            pending.Remove(key);
        }
        var next = start?.AsyncState as ExportStartGate;
        if (next?.Owner is { } owner && owner.Token != cancel)
            throw new ArgumentException("Export cancellation token does not match its gate");
        var old = next?.Previous;
        var replaced = old == null ? null : pending.Keys.SingleOrDefault(key =>
            gates.TryGetValue(pending[key], out var gate) && gate == old.Task);
        if (old != null && (replaced == null || old.Task.IsCompleted || old.Owner == null ||
            old.Owner.IsCancellationRequested || start!.IsCompleted || next!.Owner == old.Owner))
            throw new InvalidOperationException("Export is no longer editable");
        if (pending.ContainsKey(path) && !pending.Comparer.Equals(path, replaced))
            throw new IOException("Output already queued");
        if (pending.Count >= Limit && replaced == null) throw new InvalidOperationException("Export queue full");
        var encode = freeze();
        if (replaced != null)
        {
            // Owner-thread operations cannot release the old gate during this swap.
            gates.Remove(pending[replaced]);
            pending.Remove(replaced);
            next!.Previous = null;
            old!.Owner!.Cancel();
        }
        // An explicitly released job skips parked snapshots. Preserve FIFO for
        // ordinary callers and serialize with any parked jobs released later.
        bool immediate = start?.IsCompletedSuccessfully == true;
        bool scheduled = start?.AsyncState is ExportStartGate;
        var previous = Task.WhenAll(pending.Values.Where(t =>
            !gates.TryGetValue(t,out var gate) || gate.IsCompleted ||
            (!immediate && !(scheduled && gate.AsyncState is ExportStartGate))));
        var work = Task.Run(async () =>
        {
            await previous.WaitAsync(cancel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            // Hold the frozen snapshot without occupying a worker thread. A
            // cancelled job still enters its encode delegate to release ownership.
            if (start != null)
                await start.WaitAsync(cancel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (cancel.IsCancellationRequested) { encode(); return; }
            await encoder.WaitAsync().ConfigureAwait(false);
            try { encode(); }
            finally { encoder.Release(); }
        });
        if (start != null) gates.Add(work,start);
        pending.Add(path, work);
        return work;
    }
}
