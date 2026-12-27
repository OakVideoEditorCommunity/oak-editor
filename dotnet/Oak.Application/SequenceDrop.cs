using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    // A drop may import, create a sequence, and place linked A/V.
    // Keep all of it in one journal entry, including rollback on probe failure.
    /// <summary>Create a sequence from a drop with optional source format matching.</summary>
    public ulong CreateFromMedia(bool match,
        Footage[] sources, string[] paths, ulong? folder,
        Func<ulong, Rational, long, (long Offset, long Length)?>? selection = null) =>
        CreateFromMediaAsync(match, sources, paths, folder, selection, null).GetAwaiter().GetResult();

    public async Task<ulong> CreateFromMediaAsync(bool match, Footage[] sources, string[] paths, ulong? folder,
        Func<ulong, Rational, long, (long Offset, long Length)?>? selection, Func<string, int, int, Task>? progress)
    {
        if ((sources.Length == 0) == (paths.Length == 0)) throw new ArgumentException("Expected one media batch");
        ulong result = 0;
        await MediaGroupAsync("Drop media", async () =>
        {
            var items = paths.Length == 0 ? sources : await ImportCore(paths.Select(Path.GetFullPath).Distinct().ToArray(), folder, progress);
            // Audio preceding the first picture must not determine the video clock.
            var video = items.FirstOrDefault(i => i.Width > 0 && i.Height > 0);
            bool picture = video.Width > 0;
            var name = DropName(items[0]);
            // Ask the engine for the stream format so interlacing and
            // fractional rates survive even when a proxy is enabled.
            result = match && picture
                ? session.CreateSequenceFromFootage(video.Id, name)
                : session.CreateSequence(name, 1920, 1080, new Rational(30, 1));
            var format = Sequences.Single(s => s.Id == result);
            var kind = picture ? TrackMedia.Video : TrackMedia.Audio;
            var destination = Tracks(result).First(t => t.Media == kind && t.Index == 0).Id;
            var plan = items.Select(item =>
            {
                var duration = item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length;
                long count = FrameTime.Count(duration, format.FrameRate);
                var range = selection?.Invoke(item.Id, format.FrameRate, count) ?? (0L, count);
                return (item, range.Item1, range.Item2);
            }).ToArray();
            PlaceMediaCore(format, destination, 0, plan);
        });
        return result;
    }

    /// <summary>Derive a sequence name from the source filename.</summary>
    private string DropName(Footage source)
    {
        var stem = Path.GetFileNameWithoutExtension(source.Path);
        if (string.IsNullOrWhiteSpace(stem)) stem = "Sequence";
        var used = Sequences.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string name = stem;
        for (int i = 2; used.Contains(name); ++i) name = $"{stem} {i}";
        return name;
    }
}
