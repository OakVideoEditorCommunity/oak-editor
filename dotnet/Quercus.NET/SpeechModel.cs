using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Quercus;

/// <summary>One worker owns a Whisper context. No native pointers escape a transcription.</summary>
public sealed unsafe partial class SpeechModel : IDisposable
{
    private const string Library = "quercus_speech";
    [LibraryImport(Library, EntryPoint = "quercus_speech_open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Open(string path, int gpu);
    [LibraryImport(Library, EntryPoint = "quercus_speech_close")]
    private static partial void Close(nint model);
    [LibraryImport(Library, EntryPoint = "quercus_speech_run", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Run(nint model, float* pcm, int count, string language,
        delegate* unmanaged[Cdecl]<nint, int> abort, nint user);
    [LibraryImport(Library, EntryPoint = "quercus_speech_segment")]
    private static partial nint Segment(nint model, int index, out long start, out long end);

    private readonly object gate = new();
    private nint handle;
    public SpeechModel(string path)
    {
        handle = Open(path, 1);
        if (handle == 0) handle = Open(path, 0);
        if (handle == 0) throw new InvalidDataException("Cannot load Whisper model");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Cancelled(nint user) =>
        GCHandle.FromIntPtr(user).Target is CancellationToken { IsCancellationRequested: true } ? 1 : 0;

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

    public void Dispose()
    {
        lock (gate)
        {
            if (handle != 0) Close(handle);
            handle = 0;
        }
        GC.SuppressFinalize(this);
    }
    ~SpeechModel() => Dispose();
}
