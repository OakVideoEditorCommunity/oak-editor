using System.Collections.Concurrent;
using Oak.Application;
using Quercus;

/// <summary>Own the native singleton on one thread. CPAL may open or close a
/// stream inside Push, so moving just enumeration off the UI thread is insufficient.
/// Stop requests and the next start are ordered even if the UI moves on immediately.</summary>
internal sealed class AudioThread : IDisposable
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread owner;
    private AudioOutput? output;
    private bool disposed;
    private long underruns;
    internal long Underruns => Interlocked.Read(ref underruns);
    private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Finished => finished.Task;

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

    internal Task<long> Exchange(float[]? block, bool restart,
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
                    output ??= new AudioOutput();
                    output.SelectDevices(pair);
                }
                var device = output ?? throw new IOException("Audio output not initialized");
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

    internal void Stop(bool release = false)
    {
        if (disposed) return;
        queue.Add(() =>
        {
            try
            {
                if (release) output?.Dispose();
                else output?.Stop();
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            finally { if (release) output = null; }
        });
    }

    public void Dispose()
    {
        if (disposed) return;
        Stop(release: true);
        disposed = true;
        queue.CompleteAdding();
    }
}
