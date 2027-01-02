using Oak.Application;
using Xunit;

public sealed class DockLayoutTests
{
    private static readonly DockTab A = new(0, 0, true), B = new(1, 0, false, 780, 490);

    /// <summary>Preserve tab membership across docking and detachment.</summary>
    [Fact]
    public void RoundTripMovedAndDetachedTabs()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "state", "panels-v1.json");
            var layout = new DockLayout(1, [[], [B, A]]) { Tracks = [22, 51, 27, 53, 47] };
            layout.Save(file, [1, 1]);
            var loaded = DockLayout.Load(file, [1, 1]);
            Assert.Equal(layout.Tracks, loaded.Tracks);
            Assert.Empty(loaded.Groups[0]);
            Assert.Equal(new[] { B, A }, loaded.Groups[1]);
            new DockLayout(1, [[A], [B]]).Save(file, [1, 1]);
            Assert.Single(DockLayout.Load(file, [1, 1]).Groups[0]);
            Assert.Throws<InvalidDataException>(() => DockLayout.Load(file, [1, 2]));
            File.WriteAllText(file, "null");
            Assert.Throws<InvalidDataException>(() => DockLayout.Load(file, [1, 1]));
            File.WriteAllBytes(file, new byte[65537]);
            Assert.Throws<InvalidDataException>(() => DockLayout.Load(file, [1, 1]));
        }
        finally { directory.Delete(true); }
    }

    /// <summary>Validate all layout entries before moving controls.</summary>
    [Fact]
    public void RejectIncompatibleOrIncompleteLayoutsBeforeReparenting()
    {
        // Check rejection of one invalid layout.
        void Reject(DockLayout layout) => Assert.Throws<InvalidDataException>(() => layout.Validate([1, 1]));
        new DockLayout(1, [[A with { Active = false, Closed = true }], [B with { Closed = true }]]).Validate([1, 1]);
        Reject(new(1, [[A with { Closed = true }], [B]]));
        Reject(new(2, [[A], [B]]));
        Reject(new(1, [[A], [B]]) { Tracks = [1,2,3] });
        Reject(new(1, [[A], [B]]) { Tracks = [1,2,3,4,double.NaN] });
        Reject(new(1, null!));
        Reject(new(1, [[A]]));
        Reject(new(1, [null!, [B]]));
        Reject(new(1, [[null!], [B]]));
        Reject(new(1, [[A], [A]]));
        Reject(new(1, [[A], []]));
        Reject(new(1, [[A with { Home = -1 }], [B]]));
        Reject(new(1, [[A with { Panel = 1 }], [B]]));
        Reject(new(1, [[A with { Active = false }], [B]]));
        Reject(new(1, [[A with { Height = 1 }], [B]]));
        Reject(new(1, [[A, B with { Width = 0, Height = 0, Active = true }], []]));
        Reject(new(1, [[A], [B with { Active = true }]]));
        foreach (var size in new[] { (239, 160), (16385, 160), (240, 159), (240, 16385) })
            Reject(new(1, [[A], [B with { Width = size.Item1, Height = size.Item2 }]]));
    }
}
