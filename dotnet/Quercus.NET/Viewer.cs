namespace Quercus;

public readonly record struct Footage(ulong Id, string Path, int Width, int Height, Rational Rate, Rational Length, bool HasAudio)
{
    /// <summary>True for still images, whose Length is the default five-second duration.</summary>
    public bool IsStill { get; init; }
}
public sealed record DisplayFrame(int Width, int Height, bool IsPq, ReadOnlyMemory<float> Pixels)
{
    /// <summary>Only RenderSharedAsync can produce an external image. When
    /// present, Pixels is empty and the caller owns this single-use handle.</summary>
    public VulkanImage? External { get; init; }
}

public sealed class VulkanImage : IDisposable
{
    public Microsoft.Win32.SafeHandles.SafeFileHandle File { get; }
    public ReadOnlyMemory<ulong> Metadata { get; }
    /// <summary>Adopt the exported file descriptor encoded as fd plus one, keeping the six image metadata
    /// words.</summary>
    internal VulkanImage(ulong[] info)
    {
        File = new((nint)(info[6] - 1), ownsHandle: true);
        Metadata = info.AsMemory(0, 6);
    }
    /// <summary>Close the owned descriptor when the external frame leaves the presentation
    /// pipeline.</summary>
    public void Dispose() => File.Dispose();
}

public sealed unsafe partial class EditorSession
{
    // FFmpeg's image2 demuxer reports one frame, whereas image pipes often
    // report zero duration for the same format. Neither limits trim handles.
    /// <summary>Classify still sources without mistaking audio-bearing footage for a static
    /// image.</summary>
    internal static bool IsStill(string path, Rational length, bool audio, Rational rate = default)
    {
        if (audio) return false;
        bool oneFrame = length.Numerator > 0 && length.Denominator > 0 &&
            rate.Numerator > 0 && rate.Denominator > 0 &&
            (Int128)length.Numerator * rate.Numerator == (Int128)length.Denominator * rate.Denominator;
        if (length.Numerator != 0 && !oneFrame) return false;
        return Path.GetExtension(path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".jpe" or ".jfif" or ".bmp" or ".tif" or ".tiff" or
            ".webp" or ".gif" or ".tga" or ".exr" or ".hdr" or ".dpx" or ".jp2" or ".jxl" or
            ".avif" or ".heif" or ".heic" or ".ppm" or ".pgm" or ".pbm" or ".psd" or ".svg";
    }

    /// <summary>Sequence-pixel extent of a newly placed still. Legacy clips use the full canvas.</summary>
    public (int Width, int Height)? StillExtent(ulong clip)
    {
        int width, height;
        return Native.block_still_extent(project, clip, &width, &height) != 0 ? (width, height) : null;
    }

    /// <summary>Inspect the first video stream before applying still-image duration rules.</summary>
    public bool IsStillSource(ulong id)
    {
        CheckAccess();
        return StillSource(id);
    }

    private bool StillSource(ulong id)
    {
        StreamVideoParams video = default;
        if (Native.footage_video_params(project, id, 0, &video) == 0) return false;
        return IsStill(FootagePath(id), Native.footage_video_stream_length(project, id, 0),
            Native.footage_audio_stream_count(project, id) > 0, video.frame_rate);
    }

    /// <summary>Collect bin entries backed by footage while the session owns project access.</summary>
    public IReadOnlyList<Footage> MediaItems()
    {
        CheckAccess();
        var result = new List<Footage>();
        foreach (var id in BinItems())
        {
            if (Native.footage_filename(project, id, null, 0) <= 0) continue;
            StreamVideoParams video = default;
            bool hasVideo = Native.footage_video_params(project, id, 0, &video) != 0;
            var path = FootagePath(id);
            bool audio = Native.footage_audio_stream_count(project, id) > 0;
            var length = hasVideo ? Native.footage_video_stream_length(project, id, 0) : Native.footage_duration(project, id);
            bool still = hasVideo && IsStill(path, length, audio, video.frame_rate);
            if (still) length = new(5, 1);
            result.Add(new(id, path, video.width, video.height, video.frame_rate, length, audio) { IsStill = still });
        }
        return result;
    }

    /// <summary>Read sequence duration in the engine’s rational time base.</summary>
    public Rational SequenceLength(ulong id)
    {
        CheckAccess();
        return Native.sequence_length(project, id);
    }

    /// <summary>Use the supplied color default when the native setting cannot provide a usable
    /// value.</summary>
    private byte[] ColorSetting(ReadOnlySpan<byte> key, ReadOnlySpan<byte> fallback)
    {
        Span<byte> text = stackalloc byte[128];
        fixed (byte* name = key, buffer = text)
        {
            int size = Native.project_setting(project, name, (nuint)key.Length, buffer, (nuint)text.Length);
            if (size >= text.Length) throw new InvalidDataException("Invalid color setting");
            return size <= 0 ? fallback.ToArray() : text[..size].ToArray();
        }
    }

    /// <summary>Render an independent, tightly packed display frame. The process
    /// supports a single active project color pipeline. A running native render
    /// retains the project, and cancellation suppresses delivery of its result.</summary>
    public Task<DisplayFrame> RenderAsync(ulong viewer, Rational time, int width, int height,
        CancellationToken cancel = default) => RenderAsync(viewer, null, time, width, height, cancel);

    /// <summary>Render into a tightly packed caller-owned buffer. The caller must
    /// give the worker exclusive access through completion, and must not reuse
    /// the buffer while any consumer retains the returned frame.</summary>
    public Task<DisplayFrame> RenderIntoAsync(ulong viewer, Rational time, int width, int height,
        float[] destination, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (width <= 0 || height <= 0 || (long)width * height != destination.LongLength / 4 ||
            destination.Length % 4 != 0) throw new ArgumentException("Invalid RGBA buffer", nameof(destination));
        return RenderAsync(viewer, null, time, width, height, cancel, destination: destination);
    }

    /// <summary>Request a shareable Vulkan display image with a CPU fallback.
    /// Dispose External after importing it. Never use this for CPU scopes.</summary>
    public Task<DisplayFrame> RenderSharedAsync(ulong viewer, Rational time, int width, int height,
        CancellationToken cancel = default) =>
        RenderAsync(viewer, null, time, width, height, cancel, share: OperatingSystem.IsLinux());

    // Only touched while holding renderLock. It never escapes when the
    // native call hands off a texture instead of filling the fallback buffer.
    private static float[]? spare;

    /// <summary>Render one camera angle independently of the program output for the multicam
    /// grid.</summary>
    public Task<DisplayFrame> RenderAngleAsync(Multicam camera, Angle angle, Rational time,
        int width, int height, CancellationToken cancel = default, bool forcePq = false)
    {
        CheckAccess();
        // The live tile includes the host cut's grade. Render just its track
        // in timeline time, excluding titles and unrelated upper tracks.
        // Other tiles stay in source time and retain only their own effects.
        if (camera.HostSequence is ulong host && (uint)camera.Current < camera.Angles.Count &&
            camera.Angles[camera.Current].Track == angle.Track)
        {
            ulong track = Native.block_track(project, camera.Clip);
            if (Native.node_id_is_valid(track) != 0 &&
                Native.track_block_containing_time(project, track, time) == camera.Clip)
                return RenderAsync(host, track, time, width, height, cancel, forcePq: forcePq);
        }
        var local = Native.block_media_time(project, camera.Clip, time);
        return RenderAsync(camera.SourceSequence, angle.Track, local, width, height, cancel, forcePq: forcePq);
    }

    /// <summary>Pin the CPU fallback during native rendering and transfer any exported image to the
    /// returned frame only on success.</summary>
    private Task<DisplayFrame> RenderAsync(ulong viewer, ulong? track, Rational time, int width, int height,
        CancellationToken cancel, bool thumbnail = false, bool forcePq = false, float[]? destination = null, bool share = false)
    {
        CheckAccess();
        if (Native.node_id_is_valid(viewer) == 0 || time.Denominator <= 0 || time.Numerator < 0)
            throw new ArgumentException("Invalid viewer or time");
        if (width <= 0 || height <= 0 || (long)width * height > Array.MaxLength / 16)
            throw new ArgumentOutOfRangeException(nameof(width));
        cancel.ThrowIfCancellationRequested();
        var working = "acescg"u8.ToArray();
        var gamut = ColorSetting("outputgamut"u8, "srgb"u8);
        var transfer = ColorSetting("outputtransfer"u8, "srgb"u8);
        var reference = new ProjectHandle(Native.editor_project(session));
        if (reference.IsInvalid) throw new InvalidOperationException("Cannot retain project");
        // Always enter the delegate so even a queued cancellation releases the reference.
        return Task.Run(() =>
        {
            using (reference)
            using (new OpenFxRender.Lease(cancel))
            lock (renderLock)
            {
                cancel.ThrowIfCancellationRequested();
                byte[] actual = new byte[32];
                fixed (byte* w = working, g = gamut, t = transfer, a = actual)
                {
                    if (Native.core_color_set_pipeline_settings(w, (nuint)working.Length,
                        g, (nuint)gamut.Length, t, (nuint)transfer.Length) == 0)
                        throw new InvalidDataException("Cannot set color pipeline");
                    int length = Native.core_color_get_working_space(a, (nuint)actual.Length);
                    if (length <= 0 || length >= actual.Length) throw new InvalidDataException("Missing color space");
                    if (!actual.AsSpan(0, length).SequenceEqual("acescg"u8))
                        throw new InvalidDataException("Unsupported working space");
                    bool pq = false;
                    // The native success contract initializes all RGBA components. Failed or
                    // cancelled frames never leave this method. Skip a full-frame zero fill.
                    int count = checked(width * height * 4);
                    var pixels = destination ?? (share && spare?.Length == count ? spare :
                        GC.AllocateUninitializedArray<float>(count));
                    if (share) spare = null;
                    var metadata = share ? new ulong[7] : null;
                    VulkanImage? external = null;
                    try
                    {
                        fixed (ulong* info = metadata)
                        fixed (float* data = pixels)
                        {
                            var render = new OpenFxRender.Scope(OpenFxEnabled);
                            try
                            {
                                int signal = info == null
                                    ? Native.render_preview_f32(reference, viewer, track ?? Native.node_id_invalid(),
                                        time, width, height, forcePq ? (byte)1 : (byte)0, data, (nuint)pixels.Length)
                                    : Native.render_preview_f32_or_fd(reference, viewer, track ?? Native.node_id_invalid(),
                                    time, width, height, forcePq ? (byte)1 : (byte)0, data, (nuint)pixels.Length, info);
                                if (metadata != null && metadata[6] != 0)
                                {
                                    // The native call chose the shared image path. No consumer will retain
                                    // the fallback array, so the next render may reuse it under renderLock.
                                    external = new VulkanImage(metadata);
                                    spare = pixels;
                                }
                                if (signal is not (0 or 1)) throw new InvalidDataException("Render failed");
                                pq = signal == 1;
                            }
                            finally { render.Finish(); }
                            cancel.ThrowIfCancellationRequested();
                            if (thumbnail && pq)
                            {
                                MapThumbnail(pixels);
                                pq = false;
                            }
                        }
                        cancel.ThrowIfCancellationRequested();
                        return new DisplayFrame(width, height, pq, external == null ? pixels : ReadOnlyMemory<float>.Empty)
                            { External = external };
                    }
                    catch
                    {
                        external?.Dispose();
                        throw;
                    }
                }
            }
        });
    }

    private static readonly object renderLock = new();
}
