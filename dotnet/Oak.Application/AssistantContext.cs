using Quercus;

namespace Oak.Application;

public sealed record AssistantFrame(string Timecode, byte[] Png);

[Flags]
public enum AssistantGrants
{
    None = 0, Project = 1, Media = 2, Nodes = 4, Suggest = 8, Frame = 16, Shots = 32,
    Autonomous = 64, Speech = 128, AnyFrame = 256
}

public sealed record AssistantPermissions(AssistantGrants Granted,
    Func<AssistantGrants, CancellationToken, Task<bool>> Request, AutonomousTools? Reader, bool AutoConfirm = false);

public static class AssistantContext
{
    // This preference file contains switches only. A
    // different API path on the same server is a different recipient.
    /// <summary>Restore context choices only from the selected service’s preference file.</summary>
    public static AssistantGrants Read(string directory, string endpoint)
    {
        string file = FileFor(directory, endpoint);
        return File.Exists(file) && int.TryParse(File.ReadAllText(file), out int bits) && bits is >= 0 and < 512
            ? (AssistantGrants)bits : AssistantGrants.None;
    }

    /// <summary>Persist the selected grants independently for each endpoint.</summary>
    public static void Write(string directory, string endpoint, AssistantGrants value)
    {
        string file = FileFor(directory, endpoint);
        Directory.CreateDirectory(directory);
        var temp = file + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, ((int)value).ToString(System.Globalization.CultureInfo.InvariantCulture));
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>Derive the preferences path without using an endpoint as a literal filename.</summary>
    private static string FileFor(string directory, string endpoint)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(endpoint));
        return Path.Combine(directory, Convert.ToHexString(hash) + ".context");
    }

    // Sample the middle of each visible edit interval. Spread a limited
    // request across long sequences instead of sending only their opening.
    /// <summary>Choose representative sequence frames from visible video cuts while accounting for
    /// gaps.</summary>
    public static long[] Samples(IReadOnlyList<TimelineTrack> tracks, Rational rate)
    {
        var spans = tracks.Where(t => t.Media == TrackMedia.Video && !t.Muted)
            .SelectMany(t => t.Blocks).Where(b => b.IsClip && b.Enabled)
            .Select(b => (Start: FrameTime.Count(b.Start, rate), End: FrameTime.Count(b.End, rate)))
            .Where(s => s.End > s.Start).ToArray();
        var boundaries = new SortedDictionary<long, int>();
        foreach (var (a, b) in spans)
        {
            boundaries[a] = boundaries.GetValueOrDefault(a) + 1;
            boundaries[b] = boundaries.GetValueOrDefault(b) - 1;
        }
        var frames = new List<long>();
        int active = 0;
        long previous = 0;
        foreach (var (at, change) in boundaries)
        {
            if (active > 0) frames.Add(previous + (at - previous) / 2);
            previous = at;
            active += change;
        }
        return frames.Count <= 8 ? frames.ToArray() :
            Enumerable.Range(0, 8).Select(i => frames[(int)(i * (frames.Count - 1L) / 7)]).ToArray();
    }
}
