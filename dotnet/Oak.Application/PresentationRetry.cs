namespace Oak.Application;

/// <summary>Coalesce compositor backpressure across the render and UI threads.
/// Redraw the current viewport even if playback is paused on the same frame.</summary>
public sealed class PresentationRetry(Action<Action> schedule, Action redraw) : IDisposable
{
    private int pending;
    private volatile bool disposed;

    /// <summary>Schedule at most one outstanding UI retry while the compositor is busy.</summary>
    public void Defer()
    {
        if (!disposed && Interlocked.Exchange(ref pending, 1) == 0) schedule(Retry);
    }

    /// <summary>Release the pending flag before drawing so another rejection can request a fresh
    /// retry.</summary>
    private void Retry()
    {
        Interlocked.Exchange(ref pending, 0);
        if (!disposed) redraw();
    }

    /// <summary>Suppress redraws even if a callback is already waiting in the UI queue.</summary>
    public void Dispose() => disposed = true;
}
