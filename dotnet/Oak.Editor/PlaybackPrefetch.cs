using Oak.Application;
using Quercus;

internal sealed partial class Viewer
{
    // The dispatcher owns this queue. Only the clock can publish an image.
    // Keep at most ten 4K F32 surfaces, reducing depth for larger rasters.
    // Never lower the requested resolution to extend the queue.
    private sealed record Upcoming(long Position, long Revision, CancellationTokenSource Cancel, Task<DisplayFrame> Work);
    private readonly Queue<Upcoming> upcoming = new();
    private Upcoming? tail;
    internal int PeakLookahead { get; private set; }

    /// <summary>Start lookahead only for the active image view when shared rendering is eligible
    /// again.</summary>
    internal void PrimePlayback(ProjectDocument project, ulong id)
    {
        PeakLookahead = 0;
        if (hasVideo && sharedPreview && views.SelectedIndex == 0 &&
            Environment.TickCount64 >= retrySharedAt && upcoming.Count == 0)
            QueueUpcoming(project, id);
    }

    /// <summary>Detach the tail before cancelling work so an old refill cannot extend the next playback
    /// run.</summary>
    private void DiscardUpcoming()
    {
        tail = null;
        while (upcoming.TryDequeue(out var stale)) Retire(stale);
    }

    /// <summary>Cancel a speculative request without waiting for the native renderer on the
    /// dispatcher.</summary>
    private static void Retire(Upcoming stale)
    {
        stale.Cancel.Cancel();
        _ = ReleaseAsync(stale);

        // Release even a late successful external image since nobody will display this result.
        static async Task ReleaseAsync(Upcoming stale)
        {
            try { (await stale.Work.ConfigureAwait(false)).External?.Dispose(); }
            catch (Exception) { /* Demand rendering reports errors for frames still needed. */ }
            finally { stale.Cancel.Dispose(); }
        }
    }

    /// <summary>Consume the exact position and revision requested by the playback clock, falling back to
    /// demand rendering on a miss.</summary>
    private async Task<DisplayFrame> PlaybackFrame(ProjectDocument project, ulong id, Rational time, CancellationToken token)
    {
        // A late tick may skip one frame but still hit the next queued frame.
        // The audio clock can skip several frames between draws. Retire each skipped
        // request so late GPU images are released even when they never reach the viewer.
        while (upcoming.TryPeek(out var skipped) && skipped.Position < position)
            Retire(upcoming.Dequeue());
        if (!upcoming.TryPeek(out var next) || next.Position != position || next.Revision != project.Revision)
        {
            DiscardUpcoming();
            return await project.RenderSharedAsync(id, time, width, height, token);
        }
        upcoming.Dequeue();
        if (upcoming.Count == 0) tail = null;
        using (next.Cancel)
        using (token.Register(next.Cancel.Cancel))
            return await next.Work;
    }

    /// <summary>Append one shared frame at a time within the memory budget and exclusive audio
    /// range.</summary>
    private void QueueUpcoming(ProjectDocument project, ulong id)
    {
        // Serial decode preserves codec order. Never enqueue a second worker
        // behind a slow frame or a CPU fallback, which could starve audio.
        int capacity = PreviewSurface.PrefetchDepth(width, height);
        if (upcoming.Count >= capacity || (tail != null && tail.Revision != project.Revision)) return;
        if (tail != null && (!tail.Work.IsCompletedSuccessfully || tail.Work.Result.External == null)) return;
        long current = tail?.Position ?? position;
        if (!PreviewSurface.CanPrefetchAfter(current, transport.ClockFrame, last) ||
            FrameTime.FirstSample(current + 1, rate) >= transport.PlaybackRange.EndSample ||
            HasCachedFrame(project, id, current + 1)) return;
        var cancel = new CancellationTokenSource();
        try
        {
            var time = new Rational(checked((current + 1) * rate.Denominator), rate.Numerator);
            var item = new Upcoming(current + 1, project.Revision, cancel,
                project.RenderSharedAsync(id, time, width, height, cancel.Token));
            upcoming.Enqueue(item);
            PeakLookahead = Math.Max(PeakLookahead, upcoming.Count);
            tail = item;
            if (upcoming.Count < capacity) _ = Refill(item);
        }
        catch (Exception) { cancel.Dispose(); }

        // Continue only from the same queue tail. A seek can recreate the same position with a different
        // request.
        async Task Refill(Upcoming item)
        {
            try { await item.Work; }
            catch (Exception) { return; }
            // Stop, seek, raster changes and document replacement invalidate
            // this continuation even if the new queue starts at the same time.
            if (ReferenceEquals(item, tail) && project.Revision == item.Revision)
                QueueUpcoming(project, id);
        }
    }
}
