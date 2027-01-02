using System.Diagnostics;
using Oak.Application;
using Quercus;

/// <summary>One transport per window. All state changes resume on Avalonia's dispatcher.</summary>
internal sealed class PreviewTransport : IDisposable
{
    internal event Action<StereoPeaks>? LevelsChanged;
    internal readonly record struct Bounds(long LoopFrame, long EndSample);
    internal Bounds PlaybackRange { get; private set; }
    internal long ClockFrame { get; private set; }
    internal long ClockSample { get; private set; }
    internal long Underruns => output?.Underruns ?? 0;
    internal long Queued { get; private set; }
    public Viewer? Active { get; private set; }
    private CancellationTokenSource? current;
    private IPlaybackOutput? output;
    internal PreviewTransport(IPlaybackOutput? output = null) => this.output = output;
    private sealed class DeviceFailure(string message, Exception? inner = null) : IOException(message, inner);
    internal Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Release the selected output after stopping playback so the next start resolves devices
    /// again.</summary>
    internal void ResetDevices()
    {
        Stop();
        output?.Stop(release: true);
    }

    /// <summary>Bind the transport to one viewer and preserve a sample-accurate resume point when
    /// supplied.</summary>
    public void Start(Viewer viewer, ProjectDocument document, ulong id, long frame, Rational rate,
        long end, bool audio, Action<string> report, long? resumeSample = null, long loopFrame = 0)
    {
        if (!Drained.IsCompletedSuccessfully)
        {
            report("Waiting for audio output shutdown");
            return;
        }
        Stop();
        ClockSample = resumeSample ?? FrameTime.FirstSample(frame, rate);
        PlaybackRange = new(loopFrame, end);
        ClockFrame = frame;
        Active = viewer;
        viewer.Playing(true);
        current = new();
        Completion = Run(viewer, document, id, ClockSample, rate, end, audio, current, report, loopFrame);
    }

    /// <summary>Allow a viewer to stop its own playback without interrupting another viewer that has taken
    /// over.</summary>
    public void Stop(Viewer? viewer = null)
    {
        if (Active == null || (viewer != null && viewer != Active)) return;
        var stopped = Active;
        Active = null;
        stopped.Playing(false);
        LevelsChanged?.Invoke(StereoPeaks.Silence);
        var previous = current;
        current = null;
        previous?.Cancel();
        Queued = 0;
        output?.Stop();
    }

    /// <summary>Own the cancellation source across loop passes and drain any pending mix before leaving the
    /// run.</summary>
    private async Task Run(Viewer viewer, ProjectDocument document, ulong id, long start, Rational rate,
        long end, bool audio, CancellationTokenSource run, Action<string> report, long loopFrame)
    {
        var token = run.Token;
        bool configured = false, retried = false;
        Task<float[]>? pending = null;
        try
        {
            long finalFrame = checked((long)((Int128)(end - 1) * rate.Numerator / ((Int128)48000 * rate.Denominator)));
            while (start < end)
            {
                try { await PlayOnce(start, finalFrame); }
                catch (DeviceFailure failure) when (!retried && current == run && !token.IsCancellationRequested)
                {
                    // Reopen once, resuming at the audible sample rather than the write cursor.
                    retried = true;
                    configured = false;
                    output!.Stop(release: true);
                    report((Labels.Chinese ? "正在重新连接音频设备… " : "Reconnecting audio output… ") + failure.Message);
                    if (pending != null)
                    {
                        var stale = pending;
                        pending = null;
                        await stale;
                    }
                    await Task.Delay(500, token);
                    start = ClockSample;
                    continue;
                }
                if (!viewer.LoopPlayback || token.IsCancellationRequested) break;
                start = FrameTime.FirstSample(loopFrame, rate);
                ClockSample = start;
                ClockFrame = loopFrame;
                await viewer.Pending;
                token.ThrowIfCancellationRequested();
                viewer.Tick(loopFrame);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                if (audio && current == run)
                {
                    try { ResetDevices(); }
                    catch (IOException cleanup) { Console.Error.WriteLine(cleanup.Message); }
                }
                report(error.Message);
            }
        }
        finally
        {
            if (current == run) Stop();
            if (pending != null)
            {
                try { await pending; }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) { Console.Error.WriteLine(error.Message); }
            }
            run.Dispose();
        }

        async Task<long> Send(float[]? block, bool restart)
        {
            try { return await output!.Exchange(block, restart, restart && !configured ? App.Defaults : null, token); }
            catch (IOException ex) { throw new DeviceFailure(ex.Message, ex); }
        }

        // Drive video from consumed audio frames or elapsed time for silent playback. Keep mixing ahead of
        // the playhead.
        async Task PlayOnce(long start, long finalFrame)
        {
            var levels = new PlaybackLevels();
            long cursor = start;
            if (cursor >= end) return;
            await viewer.Pending;
            token.ThrowIfCancellationRequested();
            if (audio)
            {
                int first = (int)Math.Min(24000, end - cursor);
                var block = await document.MixAsync(id, cursor, first, token);
                token.ThrowIfCancellationRequested();
                output ??= new AudioThread();
                // Ignore idle-stream underruns before the first push. Resolve a
                // saved USB interface on each play, but not on each loop.
                viewer.PrimePlayback(document, id);
                var initial = await Send(block, true);
                token.ThrowIfCancellationRequested();
                if (retried && !configured) report(Labels.Chinese ? "音频设备已重新连接" : "Audio output reconnected");
                configured = true;
                Queued = initial;
                levels.Append(cursor, block);
                cursor += first;
            }
            else viewer.PrimePlayback(document, id);
            var elapsed = Stopwatch.StartNew();
            long lastSample = -1;
            var progress = Stopwatch.StartNew();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (audio)
                {
                    var queued = await Send(null, false);
                    token.ThrowIfCancellationRequested();
                    Queued = queued;
                }
                // The write cursor leads the speakers by the number of buffered samples.
                // Use the audible position for video sync and wall time only for silent playback.
                long sample = audio ? cursor - Queued :
                    start + (long)(elapsed.Elapsed.TotalSeconds * 48000);
                // Empty while the mixer waits on a 4K decode is recoverable.
                // Only declare a device stall when it has samples to consume.
                if (sample != lastSample || Queued == 0) progress.Restart();
                if (progress.Elapsed.TotalSeconds > 2) throw new DeviceFailure("Audio output stalled");
                lastSample = sample;
                var peaks = levels.Consume(sample);
                if (peaks.HasValue) LevelsChanged?.Invoke(peaks.Value);
                if (sample >= end)
                {
                    // Keep the final partial window visible through a display refresh.
                    if (peaks.HasValue)
                    {
                        ClockSample = end - 1;
                        ClockFrame = checked((long)((Int128)(end - 1) * rate.Numerator / ((Int128)48000 * rate.Denominator)));
                        viewer.Tick(finalFrame);
                        await Task.Delay(40, token);
                    }
                    break;
                }
                long target = checked((long)((Int128)sample * rate.Numerator / ((Int128)48000 * rate.Denominator)));
                if (audio && cursor < end && cursor - sample < 33600)
                {
                    int count = (int)Math.Min(9600, end - cursor);
                    // Prefetch exactly one block without blocking video ticks.
                    pending ??= document.MixAsync(id, cursor, count, token);
                    if (pending.IsCompleted)
                    {
                        var ready = pending;
                        pending = null;
                        var block = await ready;
                        token.ThrowIfCancellationRequested();
                        var remaining = await Send(block, false);
                        token.ThrowIfCancellationRequested();
                        Queued = remaining;
                        levels.Append(cursor, block);
                        cursor += count;
                    }
                }
                ClockSample = sample;
                ClockFrame = target;
                viewer.Tick(target);
                // Wake near the next frame boundary without spinning or polling the audio device faster throughout the frame.
                long remainingSamples = FrameTime.FirstSample(target + 1, rate) - sample;
                await Task.Delay((int)Math.Clamp(remainingSamples / 48, 1, 4), token);
            }
            await viewer.Pending;
            token.ThrowIfCancellationRequested();
            viewer.Tick(finalFrame);
        }
    }

    internal Task Drained { get; private set; } = Task.CompletedTask;

    /// <summary>Expose the audio thread drain to shutdown after closing the transport to further
    /// work.</summary>
    public void Dispose()
    {
        Stop();
        if (output == null) return;
        output.Dispose();
        Drained = output.Finished;
        output = null;
    }
}
