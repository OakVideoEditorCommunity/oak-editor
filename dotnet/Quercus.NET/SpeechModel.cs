using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Quercus;

/// <summary>One worker owns a Whisper context. No native pointers escape a transcription.</summary>
public sealed unsafe partial class SpeechModel : IDisposable
{
    private const string Library = "quercus_speech";
    /// <summary>Load a local recognition model with the requested acceleration policy.</summary>
    [LibraryImport(Library, EntryPoint = "quercus_speech_open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Open(string path, int gpu);
    /// <summary>Release a native recognition context.</summary>
    [LibraryImport(Library, EntryPoint = "quercus_speech_close")]
    private static partial void Close(nint model);
    /// <summary>Run recognition with a caller-provided cancellation callback.</summary>
    [LibraryImport(Library, EntryPoint = "quercus_speech_run", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Run(nint model, float* pcm, int count, string language,
        delegate* unmanaged[Cdecl]<nint, int> abort, nint user);
    /// <summary>Read one recognized segment and its millisecond boundaries.</summary>
    [LibraryImport(Library, EntryPoint = "quercus_speech_segment")]
    private static partial nint Segment(nint model, int index, out long start, out long end);

    private readonly object gate = new();
    private nint handle;
    /// <summary>Try an accelerated model first and retry with CPU processing if opening fails.</summary>
    public SpeechModel(string path)
    {
        handle = Open(path, 1);
        if (handle == 0) handle = Open(path, 0);
        if (handle == 0) throw new InvalidDataException("Cannot load Whisper model");
    }

    /// <summary>Read the pinned cancellation state from the native callback.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Cancelled(nint user) =>
        GCHandle.FromIntPtr(user).Target is CancellationToken { IsCancellationRequested: true } ? 1 : 0;

    /// <summary>Serialize recognition on this model and copy segment text before another run.</summary>
    public (long StartMs, long EndMs, string Text)[] Recognize(float[] pcm, string language, CancellationToken cancel)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(handle == 0, this);
            cancel.ThrowIfCancellationRequested();
            var state = GCHandle.Alloc(cancel);
            int count;
            try
            {
                fixed (float* data = pcm)
                    count = Run(handle, data, pcm.Length, language, &Cancelled, GCHandle.ToIntPtr(state));
            }
            finally { state.Free(); }
            cancel.ThrowIfCancellationRequested();
            if (count < 0) throw new InvalidDataException("Speech recognition failed");
            var result = new (long, long, string)[count];
            for (int i = 0; i < count; i++)
            {
                var text = Segment(handle, i, out long start, out long end);
                result[i] = (start, end, Marshal.PtrToStringUTF8(text)?.Trim() ?? "");
            }
            return result;
        }
    }

    /// <summary>Close the model under the recognition lock and suppress finalization.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (handle != 0) Close(handle);
            handle = 0;
        }
        GC.SuppressFinalize(this);
    }
    /// <summary>Release the native model if its owner omitted explicit disposal.</summary>
    ~SpeechModel() => Dispose();
}
