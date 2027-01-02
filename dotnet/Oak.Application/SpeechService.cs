using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quercus;

namespace Oak.Application;

public sealed record SpeechSegment(double Start, double End, string Text);

[JsonSerializable(typeof(SpeechSegment[]))]
internal partial class SpeechJson : JsonSerializerContext { }

/// <summary>Local-only transcription. Only timed text can leave this service.</summary>
public sealed class SpeechService
{
    public static SpeechService Default { get; } = new(OakPaths.Current);
    private readonly OakPaths paths;
    private string Config => Path.Combine(paths.Config, "speech.txt");
    public string ModelPath { get; private set; }
    public string Language { get; private set; } = "auto";
    public bool Ready => File.Exists(ModelPath);
    private readonly SemaphoreSlim worker = new(1);
    /// <summary>Resolve the local model and recognition preferences.</summary>
    internal SpeechService(OakPaths paths)
    {
        this.paths = paths;
        ModelPath = SpeechDownload.Base.Destination(paths);
        try
        {
            if (File.Exists(Config) && File.ReadAllLines(Config) is [var path, var language] &&
                Path.IsPathFullyQualified(path) && ValidLanguage(language))
                (ModelPath, Language) = (path, language);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Accept automatic detection or a short language code.</summary>
    private static bool ValidLanguage(string code) => code == "auto" ||
        code.Length is 2 or 3 && code.All(char.IsAsciiLetterLower);

    /// <summary>Validate and persist model and language choices.</summary>
    public void Configure(string modelPath, string language)
    {
        language = language.Trim().ToLowerInvariant();
        StageModel(Config, modelPath, language);
        (ModelPath, Language) = (modelPath, language);
    }

    internal void ActivateModel(string path) => ModelPath = path;

    internal static void StageModel(string file, string modelPath, string language)
    {
        if (!ValidLanguage(language)) throw new ArgumentException("Expected auto or ISO language code");
        if (!Path.IsPathFullyQualified(modelPath) || modelPath.IndexOfAny(['\n','\r']) >= 0 || !File.Exists(modelPath))
            throw new ArgumentException("Choose a local GGML model");
        AtomicWrite(file, Encoding.UTF8.GetBytes(modelPath + "\n" + language));
    }

    /// <summary>Publish speech data through a temporary file.</summary>
    private static void AtomicWrite(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options)) stream.Write(bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>Install the chosen model with progress and cancellation.</summary>
    public async Task DownloadAsync(SpeechDownload model, IProgress<double> progress, CancellationToken cancel, bool activate = true)
    {
        if (model != SpeechDownload.Base && model != SpeechDownload.Turbo)
            throw new ArgumentException("Unknown speech model", nameof(model));
        string path = model.Destination(paths);
        using var client = new HttpClient();
        await using var input = await client.GetStreamAsync(model.Url, cancel);
        await model.StoreAsync(input, path, progress, cancel);
        if (activate) Configure(path, Language);
    }

    // Hash the actual mix so edits, proxy changes and external media replacements
    // cannot return an obsolete transcript. Never persist the PCM or source paths.
    /// <summary>Key transcript reuse by audio, model and language.</summary>
    internal static string Key(float[] samples, string model, string language)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"v1:{model}:{language}:"));
        hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Map recognizer millisecond boundaries into the requested window.</summary>
    internal static SpeechSegment[] Normalize(IEnumerable<(long StartMs, long EndMs, string Text)> cues, double length)
    {
        var result = new List<SpeechSegment>();
        double cursor = 0;
        foreach (var (from, to, text) in cues)
        {
            double start = Math.Max(cursor, from / 1000d), end = Math.Min(length, to / 1000d);
            if (end <= start || string.IsNullOrWhiteSpace(text)) continue;
            result.Add(new(start, end, text.Trim()));
            cursor = end;
        }
        return result.ToArray();
    }

    /// <summary>Recognize audio for one document revision and reuse matching cached data.</summary>
    public async Task<SpeechSegment[]> TranscribeAsync(ProjectDocument document, ulong viewer,
        double startSeconds, double durationSeconds, IProgress<double>? progress, CancellationToken cancel)
    {
        if (!Ready) throw new InvalidOperationException("Choose a Whisper model first");
        var source = document.Sources.FirstOrDefault(s => s.Id == viewer);
        var length = source.Id != 0 && source.HasAudio ? source.Length :
            document.Sequences.Any(s => s.Id == viewer) ? document.Length(viewer) :
            throw new ArgumentException("No audio stream");
        double end = Math.Min(startSeconds + durationSeconds, (double)length.Numerator / length.Denominator);
        if (!double.IsFinite(startSeconds) || !double.IsFinite(durationSeconds) || !double.IsFinite(end)
            || startSeconds < 0 || end <= startSeconds) throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        long first = checked((long)Math.Round(startSeconds * 48000)), last = checked((long)Math.Round(end * 48000));
        var revision = document.Revision;
        string path = ModelPath, language = Language;
        var file = new FileInfo(path);
        string model = $"{file.FullName}:{file.Length}:{file.LastWriteTimeUtc.Ticks}";
        var result = new List<SpeechSegment>();
        await worker.WaitAsync(cancel);
        SpeechModel? engine = null;
        // Abort if a timeline edit invalidates captured audio.
        void Check()
        {
            cancel.ThrowIfCancellationRequested();
            if (revision != document.Revision) throw new InvalidOperationException("Project changed during transcription");
        }
        try
        {
            // MixAsync must start on the owning UI thread. Bound working memory
            // independently of project length, even for multi-hour interviews.
            for (long pos = first; pos < last;)
            {
                Check();
                long start = pos, until = Math.Min(last, pos + 60 * 48000);
                float[] pcm = new float[(until - pos) / 3];
                while (pos < until)
                {
                    Check();
                    int frames = (int)Math.Min(480000, until - pos);
                    var block = await document.MixAsync(viewer, pos, frames, cancel);
                    int offset = (int)((pos - start) / 3);
                    await Task.Run(() => SpeechAudio.Downsample(block).CopyTo(pcm, offset), cancel);
                    pos += frames;
                }
                Check();
                var cues = await Task.Run(() =>
                {
                    if (!pcm.Any(v => Math.Abs(v) > 0.00001f)) return Array.Empty<SpeechSegment>();
                    string cache = Path.Combine(paths.Cache, "speech", Key(pcm, model, language) + ".json");
                    var type = SpeechJson.Default.SpeechSegmentArray;
                    try
                    {
                        if (File.Exists(cache) && JsonSerializer.Deserialize(File.ReadAllBytes(cache), type) is {} hit)
                            return hit;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                    engine ??= new SpeechModel(path);
                    var lines = Normalize(engine.Recognize(pcm, language, cancel), pcm.Length / 16000d);
                    try { AtomicWrite(cache, JsonSerializer.SerializeToUtf8Bytes(lines, type)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    return lines;
                }, cancel);
                Check();
                double origin = start / 48000d;
                result.AddRange(cues.Select(c => new SpeechSegment(origin + c.Start, origin + c.End, c.Text)));
                progress?.Report((double)(pos - first) / (last - first));
            }
            return result.ToArray();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { throw new InvalidOperationException("Whisper backend unavailable", ex); }
        finally
        {
            try { if (engine != null) await Task.Run(engine.Dispose); }
            finally { worker.Release(); }
        }
    }
}
