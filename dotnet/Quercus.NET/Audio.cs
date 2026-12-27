namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Mix one bounded range of a sequence or source as interleaved
    /// stereo float samples at 48 kHz. Sample positions are per channel.</summary>
    public Task<float[]> MixAsync(ulong viewer, long start, int frames, CancellationToken cancel = default)
    {
        CheckAccess();
        if (start < 0 || frames is <= 0 or > 480000 || start > long.MaxValue - frames)
            throw new ArgumentOutOfRangeException(nameof(frames));
        cancel.ThrowIfCancellationRequested();
        var handle = new ProjectHandle(Native.editor_project(session));
        if (handle.IsInvalid) throw new InvalidOperationException("Cannot retain audio project");
        return Task.Run(() =>
        {
            using (handle)
            lock (renderLock)
            {
                cancel.ThrowIfCancellationRequested();
                var range = new TimeRange { in_ = new(start, 48000), @out = new(start + frames, 48000) };
                ulong task = Native.task_audio_render(handle, viewer, range, 48000, 3);
                if (task == 0) throw new InvalidDataException("Audio task creation failed");
                try
                {
                    using var registration = cancel.Register(() => Native.task_cancel(task));
                    bool success = Native.task_wait(task) != 0;
                    cancel.ThrowIfCancellationRequested();
                    if (!success)
                    {
                        byte* message = stackalloc byte[512];
                        int n = Native.task_error(task, message, 512);
                        throw new InvalidDataException(n is > 0 and < 512 ? Utf8.GetString(message, n) : "Audio mix failed");
                    }
                    nint audio = Native.task_take_audio(task);
                    if (audio == 0) throw new InvalidDataException("Missing audio block");
                    try
                    {
                        AudioBlockInfo info;
                        if (Native.audio_buffer_info(audio, &info) == 0)
                            throw new InvalidDataException("Missing audio descriptor");
                        BufferShape.Audio(info, frames);
                        var samples = new float[frames * 2];
                        fixed (float* data = samples)
                            if (Native.audio_buffer_copy_samples(audio, data, info.sample_count) != info.sample_count)
                                throw new InvalidDataException("Short audio block");
                        cancel.ThrowIfCancellationRequested();
                        return samples;
                    }
                    finally { Native.audio_buffer_release(audio); }
                }
                finally { Native.task_release(task); }
            }
        });
    }

    /// <summary>Place an audio range using sequence frames and an independent source offset.</summary>
    public ulong PlaceAudio(ulong footage, nuint track, long start, long end, long sourceStart = 0)
    {
        if (start < 0 || end <= start || sourceStart < 0) throw new ArgumentException("Invalid clip range");
        return RunEdit(EditOperation.PlaceFootageClip, new()
        {
            a = footage, kind = 1, track_index = track, in_ts = start, out_ts = end, media_in_ts = sourceStart
        }, "").primary;
    }
}

/// <summary>Process-wide 48 kHz stereo output. All operations, including
/// Dispose, run on the owner thread. The native clock counts consumed frames.</summary>
public sealed unsafe partial class AudioOutput : IDisposable
{
    private static int active;
    private readonly int owner = Environment.CurrentManagedThreadId;
    private bool disposed;

    /// <summary>Claim the process-wide audio manager on the creating thread.</summary>
    public AudioOutput()
    {
        if (Interlocked.Exchange(ref active, 1) != 0)
            throw new InvalidOperationException("Audio output already active");
        try
        {
            if (Native.audio_manager_create_instance() == 0) throw new IOException("Audio manager unavailable");
        }
        catch { Interlocked.Exchange(ref active, 0); throw; }
    }

    /// <summary>Require a live manager on its owner thread before touching the device.</summary>
    private void Check()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Environment.CurrentManagedThreadId != owner) throw new InvalidOperationException("Wrong audio thread");
    }

    public long QueuedFrames { get { Check(); return RequireCount(Native.audio_manager_output_queued_frames()); } }

    /// <summary>Reject native error sentinels before using a count as a clock position.</summary>
    private static long RequireCount(long count) =>
        count >= 0 ? count : throw new IOException("Audio output is unavailable");

    /// <summary>Drain the underrun counter so inserted silence can be distinguished from played
    /// media.</summary>
    public long TakeUnderrunFrames()
    {
        Check();
        return RequireCount(Native.audio_manager_take_output_underrun_frames());
    }

    public double Seconds
    {
        get
        {
            Check();
            double time;
            return Native.audio_manager_seconds(&time) != 0 ? time : throw new IOException("No audio clock");
        }
    }

    /// <summary>Queue interleaved samples for playback after checking the buffer shape.</summary>
    public void Push(ReadOnlySpan<float> samples)
    {
        Check();
        if (samples.IsEmpty || samples.Length % 2 != 0) throw new ArgumentException("Expected stereo frames");
        AudioParams format = new() { sample_rate = 48000, channel_layout = 3, format = 10 };
        Span<byte> error = stackalloc byte[512];
        error.Clear();
        fixed (float* data = samples)
        fixed (byte* message = error)
            if (Native.audio_manager_push_to_output(format, (byte*)data, (nuint)samples.Length * sizeof(float), message, 512) == 0)
                throw new IOException(System.Text.Encoding.UTF8.GetString(error).TrimEnd('\0'));
    }

    /// <summary>Stop output without giving up ownership of the manager.</summary>
    public void Stop()
    {
        Check();
        if (Native.audio_manager_stop_output() == 0 || Native.audio_manager_reset_output_clock() == 0)
            throw new IOException("Cannot reset audio output");
    }

    /// <summary>Release the native manager before allowing another output instance.</summary>
    public void Dispose()
    {
        if (disposed) return;
        Check();
        try { Stop(); }
        finally
        {
            Native.audio_manager_destroy_instance();
            disposed = true;
            Interlocked.Exchange(ref active, 0);
        }
    }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Insert video and audio on the requested tracks together, preserving one undo operation.</summary>
    public void PlaceLinked(ulong footage, long start, long end, long sourceStart = 0, nuint video = 0, nuint audio = 0)
    {
        if (start < 0 || end <= start || sourceStart < 0) throw new ArgumentException("Invalid clip range");
        QuercusTrackPlacement* placements = stackalloc QuercusTrackPlacement[2];
        placements[0] = new() { kind = 0, index = video };
        placements[1] = new() { kind = 1, index = audio };
        ulong* ids = stackalloc ulong[2];
        var result = RunEdit(EditOperation.PlaceFootageClipsLinked, new()
        {
            a = footage, in_ts = start, out_ts = end, media_in_ts = sourceStart, placements = (nint)placements,
            placements_len = 2, result_ids = (nint)ids, result_ids_capacity = 2
        }, "");
        if (result.ids_len != 2 || Native.node_id_is_valid(ids[0]) == 0 || Native.node_id_is_valid(ids[1]) == 0)
            throw new InvalidDataException("Missing linked clips");
    }
}
