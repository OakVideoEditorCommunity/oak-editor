using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oak.Application;

/// <summary>Home and panel are stable indices in the versioned workspace schema.
/// Never persist translated captions or compositor-specific screen coordinates.</summary>
public sealed record DockTab(int Home, int Panel, bool Active, int Width = 0, int Height = 0, bool Closed = false)
{
    [JsonIgnore] public bool Floating => Width != 0;
}

public sealed record DockLayout(int Version, DockTab[][] Groups)
{
    // Positive tracks are star weights, negative tracks are pixels. Zero denotes a hidden pane.
    public double[]? Tracks { get; init; }

    // Reject the entire snapshot before moving any control. In particular, a
    // partially written layout must never strand a viewer in an invisible host.
    /// <summary>Check the layout version and panel references against the available dock groups.</summary>
    public void Validate(int[] counts)
    {
        if (Version != 1 || Groups == null || Groups.Length != counts.Length) throw new InvalidDataException();
        if (Tracks != null && (Tracks.Length is not (5 or 7) ||
            Tracks.Any(n => !double.IsFinite(n) || Math.Abs(n) > 65536))) throw new InvalidDataException();
        var seen = new HashSet<(int, int)>();
        foreach (var group in Groups)
        {
            if (group == null) throw new InvalidDataException();
            int visible = 0, active = 0;
            foreach (var tab in group)
            {
                if (tab == null || (uint)tab.Home >= counts.Length || (uint)tab.Panel >= counts[tab.Home] ||
                    !seen.Add((tab.Home, tab.Panel))) throw new InvalidDataException();
                if (tab.Closed && tab.Active) throw new InvalidDataException();
                if (tab.Floating)
                {
                    if (tab.Active || tab.Width is < 240 or > 16384 || tab.Height is < 160 or > 16384)
                        throw new InvalidDataException();
                }
                else
                {
                    if (tab.Height != 0) throw new InvalidDataException();
                    if (!tab.Closed) visible++;
                    if (tab.Active) active++;
                }
            }
            if (active != Math.Min(visible, 1)) throw new InvalidDataException();
        }
        if (seen.Count != counts.Sum()) throw new InvalidDataException();
    }

    /// <summary>Read a persisted layout against the current panel inventory.</summary>
    public static DockLayout Load(string file, int[] counts)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 65536) throw new InvalidDataException();
        var layout = JsonSerializer.Deserialize(stream, DockJson.Default.DockLayout) ?? throw new InvalidDataException();
        layout.Validate(counts);
        return layout;
    }

    /// <summary>Validate dock membership before writing the layout.</summary>
    public void Save(string file, int[] counts)
    {
        Validate(counts);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, DockJson.Default.DockLayout));
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }
}

[JsonSerializable(typeof(DockLayout))]
internal partial class DockJson : JsonSerializerContext;
