namespace Quercus;

public enum ExportPreset { H264, Wave, ProRes, Hevc, H264Mkv, Flac, M4a }

public sealed unsafe partial class EditorSession
{
    /// <summary>Choose a filename extension from the export container.</summary>
    public static string ExportExtension(ExportPreset preset) => preset switch
    {
        ExportPreset.H264 or ExportPreset.Hevc => ".mp4",
        ExportPreset.H264Mkv => ".mkv",
        ExportPreset.Wave => ".wav",
        ExportPreset.ProRes => ".mov",
        ExportPreset.Flac => ".flac",
        ExportPreset.M4a => ".m4a",
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    /// <summary>Map a preset to the engine’s format and codec identifiers.</summary>
    internal static (int Format, int VideoCodec, int AudioCodec) ExportCodecs(ExportPreset preset) => preset switch
    {
        ExportPreset.H264 => (2, 1, 12),
        ExportPreset.Wave => (7, 1, 13),
        ExportPreset.ProRes => (4, 6, 13),
        ExportPreset.Hevc => (2, 3, 12),
        ExportPreset.H264Mkv => (1, 1, 12),
        ExportPreset.Flac => (10, 1, 16),
        ExportPreset.M4a => (14, 1, 12),
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    private readonly ExportQueue exports = new();

    /// <summary>Encode the requested sequence with cancellation and destination replacement
    /// checks.</summary>
    public Task ExportAsync(ulong id, string destination, ExportPreset preset, bool captions,
        IProgress<double>? progress = null, CancellationToken cancel = default, VideoQuality? quality = null, ExportSettings? settings = null, Task? start = null,
        ExportReplacement? replacement = null)
    {
        CheckAccess();
        cancel.ThrowIfCancellationRequested();
        if (quality is not null && preset is not (ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc))
            throw new ArgumentException("Quality is only supported for H.264 and HEVC video exports", nameof(quality));
        string path = Path.GetFullPath(destination);
        bool video = preset is ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc or ExportPreset.ProRes;
        bool proRes = preset == ExportPreset.ProRes;
        var codecs = ExportCodecs(preset);
        if (!Path.GetExtension(path).Equals(ExportExtension(preset), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid export extension");
        ExportReplacement.Validate(path, replacement);
        var sequence = VideoSequences().Single(s => s.Id == id);
        var length = SequenceLength(id);
        if (length.Numerator <= 0 || length.Denominator <= 0) throw new InvalidOperationException("Empty sequence");
        if (video && ((sequence.Width | sequence.Height) & 1) != 0)
            throw new InvalidOperationException("Video export requires even dimensions");
        settings ??= new();
        if (!video && !settings.IncludeAudio || settings.AacKbps is not (128 or 192 or 256 or 320))
            throw new ArgumentOutOfRangeException(nameof(settings));
        var duration = settings.Duration(length);
        int audioRate = settings.IncludeAudio ? settings.AacKbps * 1000 : 0;
        var qualitySettings = VideoQuality.Resolve(preset, quality, duration, audioRate);
        var options = new EncodingParams
        {
            format = codecs.Format, video_enabled = video ? (byte)1 : (byte)0,
            video_codec = codecs.VideoCodec, video_width = sequence.Width, video_height = sequence.Height,
            video_time_base_num = checked((int)sequence.FrameRate.Denominator),
            video_time_base_den = checked((int)sequence.FrameRate.Numerator),
            // U10 asks the GPU pack pass for a 16-bit container. Quercus
            // chooses YUV422P10LE as the ProRes encoder input.
            video_pixel_format = proRes ? 1 : 0, audio_enabled = settings.IncludeAudio ? (byte)1 : (byte)0, audio_codec = codecs.AudioCodec,
            audio_sample_rate = 48000, audio_channel_layout = 3, audio_bit_rate = audioRate,
            export_length_num = checked((int)duration.Numerator), export_length_den = checked((int)duration.Denominator),
            video_bit_rate = qualitySettings.BitRate, video_rate_control = qualitySettings.RateControl,
            video_quality = qualitySettings.Quality
        };
        if (settings.Range is { } range)
        {
            options.has_custom_range = 1;
            options.custom_range_in_num = checked((int)range.Start.Numerator);
            options.custom_range_in_den = checked((int)range.Start.Denominator);
            options.custom_range_out_num = checked((int)range.End.Numerator);
            options.custom_range_out_den = checked((int)range.End.Denominator);
        }
        byte[]? frozen = null;
        if (video)
        {
            var doc = ReadCaptions(id);
            frozen = captions ? doc.Encode() : doc.EncodeWithoutTracks();
        }
        return exports.Enqueue(path, () =>
        {
            var snapshot = new ProjectHandle(Native.project_deep_copy(project));
            if (snapshot.IsInvalid) throw new InvalidOperationException("Cannot snapshot project");
            return () =>
            {
                using (snapshot)
                {
                    cancel.ThrowIfCancellationRequested();
                    // The queue has already awaited the start signal. Propagate
                    // faulted or cancelled signals inside the snapshot lifetime.
                    start?.GetAwaiter().GetResult();
                    using var lease = new OpenFxRender.Lease(cancel);
                    cancel.ThrowIfCancellationRequested();
                    WriteExport(path, file => Encode(snapshot, id, file, options, frozen, progress, cancel), cancel, replacement);
                }
            };
        }, start, cancel);
    }

    /// <summary>Stage output before publishing it to the approved destination.</summary>
    private static void WriteExport(string path, Action<string> write, CancellationToken cancel, ExportReplacement? replacement)
    {
        string parent = Path.GetDirectoryName(path)!;
        string stage = Path.Combine(parent, $".oak-export-{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string file = Path.Combine(stage, "render" + Path.GetExtension(path));
        try
        {
            write(file);
            if (new FileInfo(file).Length == 0) throw new IOException("Empty export");
            ExportReplacement.Publish(file, path, replacement, cancel);
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(stage);
        }
    }

    // The native codec stores the staged output path in a 1024-byte C string.
    /// <summary>Validate and encode a path for the native exporter.</summary>
    internal static byte[] ExportPath(string file)
    {
        if (file.Length == 0 || file.Contains('\0')) throw new ArgumentException("Invalid export path", nameof(file));
        byte[] path = Utf8.GetBytes(file);
        if (path.Length >= 1024) throw new PathTooLongException("The export staging path exceeds 1023 UTF-8 bytes");
        return path;
    }

    /// <summary>Keep encoder inputs alive through the native export and report progress.</summary>
    private static void Encode(ProjectHandle project, ulong id, string file, EncodingParams options,
        byte[]? captions, IProgress<double>? progress, CancellationToken cancel)
    {
        var path = ExportPath(file);
        if (Native.render_manager_is_initialized() == 0 && Native.render_manager_init(1) == 0)
            throw new InvalidOperationException("Cannot start renderer");
        ulong task;
        fixed (byte* p = path, c = captions)
            task = captions == null ? Native.task_export(project, id, p, (nuint)path.Length, &options)
                : Native.task_export_captions_v1(project, id, p, (nuint)path.Length, &options, c, (nuint)captions.Length);
        if (task == 0) throw new InvalidOperationException("Export task unavailable");
        try
        {
            using var registration = cancel.Register(() => Native.task_cancel(task));
            while (Native.task_state(task) == 0)
            {
                // A new progressStart resets the worker's cancellation flag.
                // The exclusive host lease prevents these signals reaching a preview.
                if (cancel.IsCancellationRequested)
                {
                    if (OpenFxEnabled) Native.ofx_cancel_render();
                }
                else progress?.Report(Math.Clamp(Native.task_progress(task), 0, 1));
                Thread.Sleep(50);
            }
            bool ok = Native.task_wait(task) != 0;
            cancel.ThrowIfCancellationRequested();
            if (!ok) throw new IOException(GraphText((p, n) => Native.task_error(task, p, n)));
        }
        finally { Native.task_release(task); }
    }
}
