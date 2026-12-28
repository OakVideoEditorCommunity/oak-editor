namespace Quercus;

public readonly record struct Footage(ulong Id, string Path, int Width, int Height, Rational Rate, Rational Length, bool HasAudio)
{
    /// <summary>True for still images, whose Length is the default five-second duration.</summary>
    public bool IsStill { get; init; }
}
public sealed record DisplayFrame(int Width, int Height, bool IsPq, ReadOnlyMemory<float> Pixels)
{
    /// <summary>Opaque, display-encoded SDR playback. Pixels is empty for this layout.</summary>
    public ReadOnlyMemory<int> Bgra { get; init; }
    /// <summary>Only RenderSharedAsync can produce an external image. When
    /// present, Pixels is empty and the caller owns this single-use handle.</summary>
    public VulkanImage? External { get; init; }
}

public sealed class VulkanImage : IDisposable
{
    public Microsoft.Win32.SafeHandles.SafeFileHandle File { get; }
    public ReadOnlyMemory<ulong> Metadata { get; }
    internal VulkanImage(ulong[] info)
    {
        File = new((nint)(info[6] - 1), ownsHandle: true);
        Metadata = info.AsMemory(0, 6);
    }
    public void Dispose() => File.Dispose();
}

public sealed unsafe partial class EditorSession
{
    // FFmpeg's image2 demuxer reports one frame, whereas image pipes often
    // report zero duration for the same format. Neither limits trim handles.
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

    private bool StillSource(ulong id)
    {
        StreamVideoParams video = default;
        if (Native.footage_video_params(project, id, 0, &video) == 0) return false;
        return IsStill(FootagePath(id), Native.footage_video_stream_length(project, id, 0),
            Native.footage_audio_stream_count(project, id) > 0, video.frame_rate);
    }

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

    public Rational SequenceLength(ulong id)
    {
        CheckAccess();
        return Native.sequence_length(project, id);
    }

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

    public Task<DisplayFrame> RenderPlaybackAsync(ulong viewer, Rational time, int width, int height,
        long frame, long distance, ulong generation, bool share, CancellationToken cancel = default, float[]? destination = null, int[]? bgra = null) =>
        RenderAsync(viewer, null, time, width, height, cancel, share: share,
            destination: destination, bgra: bgra, playback: (frame, distance, generation));

    private Task<DisplayFrame> RenderAsync(ulong viewer, ulong? track, Rational time, int width, int height,
        CancellationToken cancel, bool thumbnail = false, bool forcePq = false, float[]? destination = null,
        bool share = false, int[]? bgra = null, (long Frame, long Distance, ulong Generation)? playback = null)
    {
        CheckAccess();
        if (Native.node_id_is_valid(viewer) == 0 || time.Denominator <= 0 || time.Numerator < 0)
            throw new ArgumentException("Invalid viewer or time");
        if (width <= 0 || height <= 0 || (long)width * height > Array.MaxLength / 16)
            throw new ArgumentOutOfRangeException(nameof(width));
        cancel.ThrowIfCancellationRequested();
        if (destination != null && destination.LongLength != (long)width * height * 4)
            throw new ArgumentException("Invalid playback buffer");
        share &= OperatingSystem.IsLinux();
        bool allowProxy = proxyPreviewEnabled && track == null && !thumbnail;
        var working = "acescg"u8.ToArray();
        var gamut = ColorSetting("outputgamut"u8, "srgb"u8);
        var transfer = ColorSetting("outputtransfer"u8, "srgb"u8);
        var reference = new ProjectHandle(Native.editor_project(session));
        if (reference.IsInvalid) throw new InvalidOperationException("Cannot retain project");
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
                    }
                    int count = checked(width * height * 4);
                    ulong task = playback is { } next
                        ? Native.task_video_render_playback(reference, viewer, time, width, height, 0,
                            next.Frame, next.Distance, next.Generation, forcePq ? (byte)1 : (byte)0, share ? (byte)1 : (byte)0)
                        : track is ulong angle
                            ? Native.task_video_render_track(reference, viewer, angle, time, width, height, 0,
                                forcePq ? (byte)1 : (byte)0, share ? (byte)1 : (byte)0)
                            : Native.task_video_render(reference, viewer, time, width, height, 0,
                                forcePq ? (byte)1 : (byte)0, share ? (byte)1 : (byte)0);
                    if (task == 0) throw new InvalidOperationException("Cannot start video render");
                    try
                    {
                        using var registration = cancel.Register(() => Native.task_cancel(task));
                        var render = new OpenFxRender.Scope(OpenFxEnabled);
                        int success;
                        try
                        {
                            success = Native.task_wait(task);
                            render.Finish();
                        }
                        catch
                        {
                            try { render.Finish(); } catch (OperationCanceledException) { }
                            throw;
                        }
                        cancel.ThrowIfCancellationRequested();
                        if (success == 0) throw new IOException(GraphText((p, n) => Native.task_error(task, p, n)));
                        nint frame = Native.task_take_video(task);
                        if (frame == 0) throw new InvalidDataException("Missing video frame");
                        VulkanImage? external = null;
                        try
                        {
                            VideoFrameInfo shape;
                            if (Native.video_buffer_info(frame, &shape) == 0)
                                throw new InvalidDataException("Invalid video frame");
                            if (share)
                            {
                                var metadata = new ulong[7];
                                fixed (ulong* info = metadata)
                                    Native.video_buffer_take_fd(frame, info);
                                if (metadata[6] != 0)
                                {
                                    external = new VulkanImage(metadata);
                                }
                            }
                            bool pq = Native.video_buffer_is_pq(frame) != 0;
                            float[]? pixels = null;
                            if (external == null)
                            {
                                // Quercus can forward a single proxy at its decoded size.
                                // Validate that smaller descriptor before copying into the
                                // requested raster. Never read a full canvas from a proxy.
                                bool expand = allowProxy && shape.width > 0 && shape.height > 0 &&
                                    shape.width < width && shape.height < height &&
                                    Math.Abs((long)shape.width * height - (long)shape.height * width) <= Math.Max(width, height);
                                nuint bytes = expand ? BufferShape.Camera(shape, shape.width, shape.height)
                                    : BufferShape.Camera(shape, width, height);
                                if (!expand && !pq && bgra?.Length == count / 4 && EngineLifetime.SupportsPackedPreview)
                                {
                                    fixed (int* data = bgra)
                                        if (Native.video_buffer_copy_sdr_bgra(frame, (byte*)data, (nuint)count) == (nuint)count)
                                        {
                                            cancel.ThrowIfCancellationRequested();
                                            return new DisplayFrame(width, height, false, default) { Bgra = bgra };
                                        }
                                }
                                pixels = destination ?? GC.AllocateUninitializedArray<float>(count);
                                fixed (float* data = pixels)
                                    if (Native.video_buffer_copy_bytes(frame, (byte*)data, bytes) != bytes)
                                        throw new InvalidDataException("Cannot copy video frame");
                                if (expand) BufferShape.ExpandProxy(pixels, shape.width, shape.height, width, height);
                            }
                            cancel.ThrowIfCancellationRequested();
                            if (thumbnail && pq)
                            {
                                MapThumbnail(pixels!);
                                pq = false;
                            }
                            return new DisplayFrame(width, height, pq,
                                external == null ? pixels : ReadOnlyMemory<float>.Empty) { External = external };
                        }
                        catch
                        {
                            external?.Dispose();
                            throw;
                        }
                        finally { Native.video_buffer_release(frame); }
                    }
                    finally { Native.task_release(task); }
            }
        });
    }

    private static readonly object renderLock = new();
}
