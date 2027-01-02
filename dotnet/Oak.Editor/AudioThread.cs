using System.Collections.Concurrent;
using Oak.Application;
using Quercus;

internal interface IPlaybackOutput : IDisposable
{
    long Underruns { get; }
    Task Finished { get; }
    Task<long> Exchange(float[]? block, bool restart, EditorPreferences? select, CancellationToken cancel);
    void Stop(bool release = false);
}

/// <summary>Own the native singleton on one thread. CPAL may open or close a
/// stream inside Push, so moving just enumeration off the UI thread is insufficient.
/// Stop requests and the next start are ordered even if the UI moves on immediately.</summary>
internal sealed class AudioThread : IPlaybackOutput
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread owner;
    private PreviewDevice? output;
    private bool disposed;
    private long underruns;
    public long Underruns => Interlocked.Read(ref underruns);
    private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Finished => finished.Task;

    /// <summary>Serialize device access on one background thread and signal completion after the queue
    /// drains.</summary>
    public AudioThread()
    {
        owner = new Thread(() =>
        {
            try
            {
                foreach (var action in queue.GetConsumingEnumerable()) action();
                finished.TrySetResult();
            }
            catch (Exception error) { finished.TrySetException(error); }
            finally { queue.Dispose(); }
        }) { IsBackground = true, Name = "Oak preview audio" };
        owner.Start();
    }

    /// <summary>Optionally switch devices, restart or push audio, then report queued frames without
    /// blocking the dispatcher.</summary>
    public Task<long> Exchange(float[]? block, bool restart,
        EditorPreferences? select, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var result = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add(() =>
        {
            try
            {
                cancel.ThrowIfCancellationRequested();
                if (select != null && (output == null || select.OutputDevice != "" || select.InputDevice != ""))
                {
                    var pair = AudioOutput.ResolveDevices(select.OutputDevice, select.InputDevice);
                    cancel.ThrowIfCancellationRequested();
                    output ??= new PreviewDevice(cancel);
                    output.Device.SelectDevices(pair);
                }
                var device = output?.Device ?? throw new IOException("Audio output not initialized");
                if (restart) device.Stop();
                cancel.ThrowIfCancellationRequested();
                if (block != null) device.Push(block);
                // CPAL inserts silence during temporary starvation. Drain the
                // counter without treating that silence as played media.
                var lost = device.TakeUnderrunFrames();
                if (!restart && lost > 0) Interlocked.Add(ref underruns, lost);
                result.SetResult(device.QueuedFrames);
            }
            catch (OperationCanceledException) { result.SetCanceled(cancel); }
            catch (Exception error) { result.SetException(error); }
        });
        return result.Task;
    }

    /// <summary>Queue a stop behind earlier writes, releasing the device only when requested.</summary>
    public void Stop(bool release = false)
    {
        if (disposed) return;
        queue.Add(() =>
        {
            try
            {
                if (release) output?.Dispose();
                else output?.Device.Stop();
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { if (release) output = null; }
        });
    }

    /// <summary>Enqueue the final device release before closing the queue. Finished tracks the asynchronous
    /// drain.</summary>
    public void Dispose()
    {
        if (disposed) return;
        Stop(release: true);
        disposed = true;
        queue.CompleteAdding();
    }
}

/// <summary>Serialize timeline and composition output on their respective worker threads.
/// Keep the permit until the native singleton has actually been released.</summary>
internal sealed class PreviewDevice : IDisposable
{
    private static readonly SemaphoreSlim Available = new(1, 1);
    internal AudioOutput Device { get; }

    internal PreviewDevice(CancellationToken cancel)
    {
        Available.Wait(cancel);
        try { Device = new AudioOutput(); }
        catch { Available.Release(); throw; }
    }

    public void Dispose()
    {
        try { Device.Dispose(); }
        finally { Available.Release(); }
    }
}
