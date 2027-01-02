using Oak.Application;
using Quercus;
using System.Runtime.InteropServices;

internal sealed partial class Viewer
{
    // Store native float pixels unchanged, including the transfer flag for mixed SDR/HDR.
    private sealed class Region(SequenceCacheKey key, string directory, long first) : IDisposable
    {
        private readonly int stride = checked(key.Width * key.Height * 4 * sizeof(float));
        private readonly FileStream file = new(Path.Combine(directory, $"{Guid.NewGuid():N}.frames"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        private readonly List<bool> pq = [];
        private readonly object sync = new();
        private int users;
        private bool disposed;

        internal SequenceCacheKey Key => key;
        internal int Count { get { lock (sync) return pq.Count; } }

        /// <summary>Append one raster at the region stride and retain its transfer flag for later
        /// presentation.</summary>
        internal async Task Append(DisplayFrame frame, CancellationToken cancel)
        {
            if (frame.Width != key.Width || frame.Height != key.Height || frame.Pixels.Length * sizeof(float) != stride)
                throw new InvalidDataException("Unexpected preview dimensions");
            long offset;
            lock (sync)
            {
                if (disposed) throw new OperationCanceledException();
                users++;
                offset = (long)pq.Count * stride;
            }
            try
            {
                // Publish the index only after all bytes are on disk.
                await Task.Run(() =>
                {
                    if (SequenceStorage.Available(directory) < SequenceStorage.Reserve + stride)
                        throw new IOException("Insufficient space for the sequence cache");
                    RandomAccess.Write(file.SafeFileHandle, MemoryMarshal.AsBytes(frame.Pixels.Span), offset);
                }, cancel);
                cancel.ThrowIfCancellationRequested();
                lock (sync)
                {
                    if (disposed) throw new OperationCanceledException();
                    pq.Add(frame.IsPq);
                }
            }
            catch (ObjectDisposedException) { throw new OperationCanceledException(); }
            finally { Release(); }
        }

        /// <summary>Reserve a reader while the region is live. A disposed region or an uncovered frame is a
        /// cache miss.</summary>
        internal Task<DisplayFrame>? Read(long frame, CancellationToken cancel)
        {
            long index = frame - first;
            bool transfer;
            lock (sync)
            {
                if (disposed || index < 0 || index >= pq.Count) return null;
                transfer = pq[(int)index];
                users++;
            }
            return ReadCore(index, transfer, cancel);
        }

        /// <summary>Read the requested raster at its own file offset and release the reservation even on
        /// cancellation.</summary>
        private async Task<DisplayFrame> ReadCore(long index, bool transfer, CancellationToken cancel)
        {
            try
            {
                return await Task.Run(() =>
                {
                    var pixels = new float[stride / sizeof(float)];
                    var bytes = MemoryMarshal.AsBytes(pixels.AsSpan());
                    long offset = index * stride;
                    while (!bytes.IsEmpty)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int read = RandomAccess.Read(file.SafeFileHandle, bytes, offset);
                        if (read == 0) throw new EndOfStreamException();
                        bytes = bytes[read..];
                        offset += read;
                    }
                    return new DisplayFrame(key.Width, key.Height, transfer, pixels);
                }, cancel);
            }
            finally { Release(); }
        }

        /// <summary>Reject new reads immediately but leave the file open for outstanding readers.</summary>
        public void Dispose()
        {
            bool close;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                close = users == 0;
            }
            if (close) file.Dispose();
        }

        /// <summary>Close a retired file when the last reservation returns, outside the region
        /// lock.</summary>
        private void Release()
        {
            bool close;
            lock (sync)
            {
                users--;
                close = disposed && users == 0;
            }
            if (close) file.Dispose();
        }
    }

    private readonly object cacheSync = new();
    private readonly SequenceCachePolicy cachePolicy = new();
    private readonly Dictionary<long, Region> regions = [];
    private readonly HashSet<Region> pendingRegions = [];
    /// <summary>Test the current sequence revision and raster size before scheduling another speculative
    /// render.</summary>
    private bool HasCachedFrame(ProjectDocument project, ulong id, long frame)
    {
        lock (cacheSync)
            return cachePolicy.TryFind(new(id, project.Revision, width, height), frame, out _);
    }
    private long cacheEpoch;

    internal int CachedFrames
    {
        get
        {
            lock (cacheSync)
            {
                int count = 0;
                foreach (var cached in regions.Values) count = checked(count + cached.Count);
                return count;
            }
        }
    }
    internal long CacheHits { get; private set; }

    /// <summary>Detach published and in-progress regions together before retiring their backing
    /// files.</summary>
    internal void DropRegion()
    {
        HashSet<Region> removed;
        lock (cacheSync)
        {
            removed = [.. regions.Values, .. pendingRegions];
            regions.Clear();
            pendingRegions.Clear();
            cachePolicy.Clear();
            cacheEpoch++;
        }
        foreach (var cached in removed) cached.Dispose();
    }

    /// <summary>Under the cache lock, verify that the requested document, sequence and raster still belong
    /// to this viewer.</summary>
    private bool RequestIsCurrentLocked(ProjectDocument project, ulong id, SequenceCacheKey key) =>
        ReferenceEquals(document, project) && Id == id && hasVideo &&
        key == new SequenceCacheKey(id, project.Revision, width, height);

    /// <summary>Require both the original cache epoch and membership in the pending set before committing a
    /// build.</summary>
    private bool BuildIsCurrentLocked(Region current, ProjectDocument project, ulong id, long epoch) =>
        epoch == cacheEpoch && pendingRegions.Contains(current) && RequestIsCurrentLocked(project, id, current.Key);

    /// <summary>Retire incompatible regions only if the requesting viewer state is still current.</summary>
    private bool InvalidateRegions(ProjectDocument project, ulong id, SequenceCacheKey key)
    {
        HashSet<Region> removed = [];
        lock (cacheSync)
        {
            if (!RequestIsCurrentLocked(project, id, key)) return false;
            foreach (long token in cachePolicy.RemoveStale(key))
                if (regions.Remove(token, out var stale)) removed.Add(stale);
            foreach (var pending in pendingRegions)
                if (pending.Key != key) removed.Add(pending);
            pendingRegions.RemoveWhere(pending => pending.Key != key);
        }
        foreach (var cached in removed) cached.Dispose();
        return true;
    }

    /// <summary>Turn a superseded cache build into cancellation at the next checkpoint.</summary>
    private void CheckBuild(Region current, ProjectDocument project, ulong id, long epoch)
    {
        lock (cacheSync)
            if (!BuildIsCurrentLocked(current, project, id, epoch)) throw new OperationCanceledException();
    }

    /// <summary>Try a matching region before rendering, preserving the optional playback buffer on the
    /// uncached path.</summary>
    private async Task<DisplayFrame> Preview(ProjectDocument project, ulong id, Rational time, CancellationToken cancel, float[]? buffer)
    {
        cancel.ThrowIfCancellationRequested();
        var key = new SequenceCacheKey(id, project.Revision, width, height);
        long framePosition = position;
        if (InvalidateRegions(project, id, key))
        {
            Region? source = null;
            long token = 0;
            Task<DisplayFrame>? read = null;
            lock (cacheSync)
            {
                if (cachePolicy.TryFind(key, framePosition, out token) && regions.TryGetValue(token, out source))
                    read = source.Read(framePosition, cancel);
            }
            if (source != null && read != null)
            {
                try
                {
                    var result = await read;
                    cancel.ThrowIfCancellationRequested();
                    lock (cacheSync)
                    {
                        if (RequestIsCurrentLocked(project, id, key) &&
                            cachePolicy.TryFind(key, framePosition, out long selected) && selected == token &&
                            regions.TryGetValue(token, out var active) && ReferenceEquals(active, source))
                        {
                            CacheHits++;
                            return result;
                        }
                    }
                    buffer = null;
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    cancel.ThrowIfCancellationRequested();
                    report(e.Message);
                }
            }
        }
        return buffer == null
            ? await project.RenderAsync(id, time, width, height, cancel)
            : await project.RenderIntoAsync(id, time, width, height, buffer, cancel);
    }

    /// <summary>Estimate pixel storage for the current preview raster over the requested frame
    /// count.</summary>
    internal long CacheBytes(long frames) => SequenceStorage.Bytes(frames, width, height);

    /// <summary>Build a half-open range privately and publish it only if it still matches the viewer when
    /// complete.</summary>
    internal async Task CacheFrames(long start, long end, Action<long> progress, CancellationToken cancel)
    {
        if (document is not { } project || Id is not ulong id || !hasVideo ||
            start < 0 || start >= end || end > last + 1) throw new InvalidOperationException(Labels.NoData);
        cancel.ThrowIfCancellationRequested();
        var key = new SequenceCacheKey(id, project.Revision, width, height);
        if (!InvalidateRegions(project, id, key)) throw new OperationCanceledException();
        var directory = project.CacheDirectory(() => Path.Combine(App.Defaults.CacheDirectory, "sequence"));
        Directory.CreateDirectory(directory);
        long bytes = SequenceStorage.Bytes(end - start, width, height);
        long free = SequenceStorage.Available(directory);
        if (!SequenceStorage.Fits(bytes, free))
            throw new IOException($"{Labels.Translate("menu.sequence.cache", "Cache sequence")}   {bytes / 1048576:N0} MiB > {Math.Max(0, free - SequenceStorage.Reserve) / 1048576:N0} MiB");
        long token = cachePolicy.Begin();
        long epoch;
        lock (cacheSync)
        {
            if (!RequestIsCurrentLocked(project, id, key)) throw new OperationCanceledException();
            epoch = cacheEpoch;
        }
        var current = new Region(key, directory, start);
        bool published = false;
        try
        {
            lock (cacheSync)
            {
                if (epoch != cacheEpoch || !RequestIsCurrentLocked(project, id, key)) throw new OperationCanceledException();
                pendingRegions.Add(current);
            }
            for (long i = start; i < end; i++)
            {
                cancel.ThrowIfCancellationRequested();
                CheckBuild(current, project, id, epoch);
                var time = new Rational(checked(i * rate.Denominator), rate.Numerator);
                var frame = await project.RenderAsync(id, time, width, height, cancel);
                cancel.ThrowIfCancellationRequested();
                CheckBuild(current, project, id, epoch);
                await current.Append(frame, cancel);
                CheckBuild(current, project, id, epoch);
                progress(i + 1 - start);
            }
            lock (cacheSync)
            {
                if (!BuildIsCurrentLocked(current, project, id, epoch)) throw new OperationCanceledException();
                var evicted = cachePolicy.Publish(key, start, end, token);
                regions.Add(token, current);
                published = true;
                foreach (long evictedToken in evicted)
                    if (regions.Remove(evictedToken, out var previous)) previous.Dispose();
            }
        }
        finally
        {
            lock (cacheSync) pendingRegions.Remove(current);
            if (!published) current.Dispose();
        }
    }
}

internal sealed partial class Workspace
{
    private CancellationTokenSource? caching;

    /// <summary>Cancel pending generation and retire the sequence viewer’s cached regions.</summary>
    private void ClearCache()
    {
        caching?.Cancel();
        sequenceViewer.DropRegion();
        status.Text = Labels.Translate("ui.SequenceCache.sequence_cache_cleared", "Sequence cache cleared");
    }

    /// <summary>Cache the marked interval or the full sequence with progress and cancellation in the
    /// workspace.</summary>
    private async Task CacheSequence(bool marked)
    {
        if (caching != null) { caching.Cancel(); return; }
        using var cancel = new CancellationTokenSource();
        caching = cancel;
        try
        {
            EnsureApplied();
            var seq = ActiveSequence;
            long start = 0, end = FrameTime.Count(document.Length(seq.Id), seq.FrameRate);
            if (marked)
            {
                var range = document.WorkArea(seq.Id) ?? throw new InvalidOperationException(Labels.Translate("ui.MenuCommands.mark_a_range_first", "Mark a range first"));
                start = FrameTime.Count(range.Start, seq.FrameRate);
                end = Math.Min(end, FrameTime.Count(range.End, seq.FrameRate));
            }
            if (end <= start || sequenceViewer.Id != seq.Id) throw new InvalidOperationException(Labels.NoData);
            long bytes = sequenceViewer.CacheBytes(end - start);
            if (bytes > 4L << 30)
            {
                var revision = document.Revision;
                var prompt = new Avalonia.Controls.Window { Title = Labels.Translate("ui.SequenceCache.sequence_cache", "Sequence cache"),
                    SizeToContent = Avalonia.Controls.SizeToContent.WidthAndHeight,
                    WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner };
                var no = ActionButton(Labels.Translate("ui.CameraWizard.cancel", "Cancel"), () => prompt.Close(false));
                no.IsCancel = no.IsDefault = true;
                prompt.Content = new Avalonia.Controls.StackPanel { Margin = new Avalonia.Thickness(16), Spacing = 8, Children = {
                    new Avalonia.Controls.TextBlock { Text = Labels.Translate("ui.SequenceCache.space_required", "Space required") + $"   {bytes / 1073741824d:F2} GiB" },
                    Row(no, ActionButton(Labels.Translate("ui.SequenceCache.continue", "Continue"), () => prompt.Close(true))) } };
                if (!await prompt.ShowDialog<bool>(this) || windowClosed || document.Revision != revision ||
                    sequenceViewer.Id != seq.Id) return;
            }
            transport.Stop();
            sequenceViewer.EndOverlay();
            string label = Labels.Translate("ui.SequenceCache.sequence_cache", "Sequence cache");
            await sequenceViewer.CacheFrames(start, end, n => ReportActivity($"{label}   {n}/{end - start}   Esc", Notice.Task), cancel.Token);
            ReportActivity($"{label}   {end - start}", Notice.Task);
        }
        catch (OperationCanceledException) { if (!windowClosed) status.Text = Labels.Cancelled; }
        catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); }
        finally { caching = null; }
    }
}
