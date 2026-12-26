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
    private readonly List<int[]> packedCandidates = new(2);
    private int[]? RentPacked(bool share)
    {
        if (share || !WindowBackend.SdrOnly || !EngineLifetime.SupportsPackedPreview) return null;
        int count = checked(width * height);
        packedCandidates.RemoveAll(a => a.Length != count);
        for (int i = 0; i < packedCandidates.Count; i++)
        {
            var array = packedCandidates[i];
            bool Uses(Picture? p) => p != null && p.Frame.Bgra.Equals(new ReadOnlyMemory<int>(array));
            if (Uses(image) || Uses(Volatile.Read(ref shown))) continue;
            packedCandidates.RemoveAt(i);
            return array;
        }
        return GC.AllocateUninitializedArray<int>(count);
    }

    private async Task<DisplayFrame> RenderUpcoming(ProjectDocument project, ulong id, Rational time,
        long frame, long distance, bool share, CancellationToken token)
    {
        float[]? buffer = null;
        if (!share) RentPlaybackBuffer(ref buffer);
        var packed = RentPacked(share);
        var result = await project.RenderPlaybackAsync(id, time, width, height, frame, distance,
            (ulong)project.Revision, share, token, buffer, packed);
        // A display transform can fall back to float on any frame (e.g. HDR).
        if (document == project)
        {
            if (packed != null && result.Bgra.IsEmpty && packedCandidates.Count < 2) packedCandidates.Add(packed);
            if (buffer != null && result.Pixels.IsEmpty) ReturnPlaybackBuffer(buffer);
        }
        return result;
    }

    internal int PeakLookahead { get; private set; }

    internal async Task PrimePlayback(ProjectDocument project, ulong id, CancellationToken token)
    {
        PeakLookahead = 0;
        bool share = sharedPreview && Environment.TickCount64 >= retrySharedAt;
        if (hasVideo && (share || WindowBackend.SdrOnly) && views.SelectedIndex == 0 && upcoming.Count == 0)
            QueueUpcoming(project, id, share);

        // Start audio and the clock together after a bounded warm-up. A cold
        // 4K decoder can otherwise miss the first deadline and seek repeatedly.
        if (!WindowBackend.SdrOnly || tail == null) return;
        var deadline = Task.Delay(120, token);
        for (int i = 0; i < 3 && tail is { } queued; i++)
        {
            if (await Task.WhenAny(queued.Work, deadline) == deadline || !queued.Work.IsCompletedSuccessfully)
                break;
            if (ReferenceEquals(tail, queued)) QueueUpcoming(project, id, share);
        }
        token.ThrowIfCancellationRequested();
    }

    private void DiscardUpcoming()
    {
        tail = null;
        while (upcoming.TryDequeue(out var stale)) Retire(stale);
    }

    private static void Retire(Upcoming stale)
    {
        stale.Cancel.Cancel();
        _ = ReleaseAsync(stale);

        static async Task ReleaseAsync(Upcoming stale)
        {
            try { (await stale.Work.ConfigureAwait(false)).External?.Dispose(); }
            catch (Exception) { /* Demand rendering reports errors for frames still needed. */ }
            finally { stale.Cancel.Dispose(); }
        }
    }

    private async Task<DisplayFrame> PlaybackFrame(ProjectDocument project, ulong id, Rational time, bool share, CancellationToken token)
    {
        // A late tick may skip one frame but still hit the next queued frame.
        while (upcoming.TryPeek(out var skipped) && skipped.Position < position)
            Retire(upcoming.Dequeue());
        if (!upcoming.TryPeek(out var next) || next.Position != position || next.Revision != project.Revision)
        {
            DiscardUpcoming();
            return await RenderUpcoming(project, id, time, position, 0, share, token);
        }
        upcoming.Dequeue();
        if (upcoming.Count == 0) tail = null;
        using (next.Cancel)
        using (token.Register(next.Cancel.Cancel))
            return await next.Work;
    }

    private void QueueUpcoming(ProjectDocument project, ulong id, bool share)
    {
        // Serial decode preserves codec order. Never enqueue a second worker
        // behind a slow frame or a CPU fallback, which could starve audio.
        int capacity = PreviewSurface.PrefetchDepth(width, height);
        // Full float CPU fallback frames cost four times as much as packed SDR.
        if (!share && (tail == null || !tail.Work.IsCompletedSuccessfully || tail.Work.Result.Bgra.IsEmpty))
            capacity = Math.Min(capacity, 3);
        if (upcoming.Count >= capacity || (tail != null && tail.Revision != project.Revision)) return;
        if (tail != null && (!tail.Work.IsCompletedSuccessfully || share && tail.Work.Result.External == null)) return;
        // If the just-finished frame overran its deadline, start the next
        // useful frame now, before the dispatcher uploads the current one.
        long current = tail?.Position ?? Math.Max(position, transport.ClockFrame - 1);
        if (!PreviewSurface.CanPrefetchAfter(current, transport.ClockFrame - 1, last) ||
            FrameTime.FirstSample(current + 1, rate) >= transport.PlaybackRange.EndSample ||
            HasCachedFrame(project, id, current + 1)) return;
        var cancel = new CancellationTokenSource();
        try
        {
            var time = new Rational(checked((current + 1) * rate.Denominator), rate.Numerator);
            var item = new Upcoming(current + 1, project.Revision, cancel,
                RenderUpcoming(project, id, time, current + 1,
                    Math.Abs(current + 1 - transport.ClockFrame), share, cancel.Token));
            upcoming.Enqueue(item);
            PeakLookahead = Math.Max(PeakLookahead, upcoming.Count);
            tail = item;
            if (upcoming.Count < capacity) _ = Refill(item);
        }
        catch (Exception) { cancel.Dispose(); }

        async Task Refill(Upcoming item)
        {
            try { await item.Work; }
            catch (Exception) { return; }
            // Stop, seek, raster changes and document replacement invalidate
            // this continuation even if the new queue starts at the same time.
            if (ReferenceEquals(item, tail) && project.Revision == item.Revision)
                QueueUpcoming(project, id, share);
        }
    }
}
