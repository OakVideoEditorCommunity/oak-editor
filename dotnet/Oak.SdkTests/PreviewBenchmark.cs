using System.Diagnostics;
using Oak.Application;
using Quercus;

/// <summary>Unpaced, overlaid video-track throughput. Includes the managed
/// handoff. Excludes the compositor, audio clock and presentation.</summary>
internal static class PreviewBenchmark
{
    /// <summary>Measure preview performance with the supplied footage.</summary>
    public static void Run(params string[] paths)
    {
        const int warmup = 8, samples = 48, block = warmup + samples;
        if (paths is null) throw new ArgumentNullException(nameof(paths));
        if (paths.Length is not (1 or 2 or 4))
            throw new ArgumentException("Provide 1, 2 or 4 video paths.", nameof(paths));
        if (paths.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Provide non-empty video paths.", nameof(paths));
        string[] fullPaths = paths.Select(Path.GetFullPath).ToArray();
        if (fullPaths.Distinct(StringComparer.Ordinal).Count() != fullPaths.Length)
            throw new ArgumentException("Provide distinct video paths.", nameof(paths));

        using var session = EditorSession.Create();
        bool shared = Environment.GetEnvironmentVariable("OAK_BENCH_FD") == "1";
        ulong[] media = fullPaths.Select(session.Import).ToArray();
        var items = session.MediaItems().ToDictionary(item => item.Id);
        Footage[] sources = media.Select(id => items.TryGetValue(id, out Footage item)
            ? item
            : throw new InvalidDataException("Imported footage missing")).ToArray();
        Footage source = sources[0];
        if (sources.Any(s => s.Width <= 0 || s.Height <= 0))
            throw new ArgumentException("Provide videos with positive dimensions.", nameof(paths));
        if (sources.Any(s => s.Width != source.Width || s.Height != source.Height))
            throw new ArgumentException("Provide videos with the same dimensions.", nameof(paths));
        if (sources.Any(s => !SameRate(s, source)))
            throw new ArgumentException("Provide videos with the same frame rate.", nameof(paths));
        if (paths.Length > 1 && sources.Any(s => !Is4K(s.Width, s.Height)))
            throw new ArgumentException("Provide 4K videos for multi-track benchmarking.", nameof(paths));
        if (sources.Any(s => FrameTime.Count(s.Length, s.Rate) < block * 2 + 4))
            throw new ArgumentException("Provide a video with at least 116 frames.");

        var viewer = session.CreateSequence("Benchmark", source.Width, source.Height, source.Rate);
        for (int i = 0; i < sources.Length; i++)
        {
            if (i > 0) session.AddTrack(TrackMedia.Video);
            session.PlaceVideo(media[i], (nuint)i, 0, block * 2 + 4);
        }
        foreach (int divisor in new[] { 1, 2 })
        {
            var (w, h) = PreviewSurface.Size(source.Width, source.Height, divisor);
            int length = checked(w * h * 4);
            var buffers = new[] { new float[length], new float[length] };
            var ms = new double[samples];
            double signal = 0;
            int imports = 0;
            for (int i = 0; i < block; i++)
            {
                int index = i + (divisor - 1) * (block + 4);
                var time = new Rational(checked(index * source.Rate.Denominator), source.Rate.Numerator);
                var destination = buffers[i % 2];
                long start = Stopwatch.GetTimestamp();
                var frame = (shared ? session.RenderSharedAsync(viewer, time, w, h)
                    : session.RenderIntoAsync(viewer, time, w, h, destination)).GetAwaiter().GetResult();
                using var image = frame.External;
                if (i >= warmup) ms[i - warmup] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (shared)
                {
                    if (image == null || image.File.IsInvalid || image.Metadata.Length != 6 ||
                        image.Metadata.Span[4] < (ulong)length * sizeof(float) || !frame.Pixels.IsEmpty)
                        throw new InvalidOperationException("Expected a dedicated GPU display image");
                    imports++;
                    continue;
                }
                if (!frame.Pixels.Equals(new ReadOnlyMemory<float>(destination)))
                    throw new InvalidOperationException("Renderer ignored output buffer");
                signal += frame.Pixels.Span[length / 2];
            }
            Console.WriteLine(FormattableString.Invariant(
                $"{w}x{h} tracks={paths.Length} samples={samples} fps={BenchmarkStatistics.FramesPerSecond(ms):F2} median_ms={BenchmarkStatistics.Median(ms):F2} p95_ms={BenchmarkStatistics.P95(ms):F2} signal={signal:R} exported={imports}"));
        }
    }

    /// <summary>Identify UHD inputs for the benchmark.</summary>
    private static bool Is4K(int width, int height) =>
        (width == 3840 && height == 2160) || (width == 2160 && height == 3840) ||
        (width == 4096 && height == 2160) || (width == 2160 && height == 4096);

    /// <summary>Compare frame rates by wide cross multiplication.</summary>
    private static bool SameRate(Footage a, Footage b) =>
        (Int128)a.Rate.Numerator * b.Rate.Denominator ==
        (Int128)b.Rate.Numerator * a.Rate.Denominator;
}
