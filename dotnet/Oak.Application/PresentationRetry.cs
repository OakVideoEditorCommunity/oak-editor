namespace Oak.Application;

/// <summary>Coalesce compositor backpressure across the render and UI threads.
/// Redraw the current viewport even if playback is paused on the same frame.</summary>
public sealed class PresentationRetry(Action<Action> schedule, Action redraw) : IDisposable
{
    private int pending;
    private volatile bool disposed;

    public void Defer()
    {
        if (!disposed && Interlocked.Exchange(ref pending, 1) == 0) schedule(Retry);
    }

    private void Retry()
    {
        Interlocked.Exchange(ref pending, 0);
        if (!disposed) redraw();
    }

    public void Dispose() => disposed = true;
}
