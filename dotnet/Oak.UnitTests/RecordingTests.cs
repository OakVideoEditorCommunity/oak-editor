using Quercus;
using Xunit;

public sealed class RecordingTests
{
    /// <summary>Preserve recording frequency while clipping full-scale samples.</summary>
    [Fact]
    public void MonoWavePreservesRateAndSaturatesPeaks()
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        file.Position = 44;
        Recording.WriteSamples(writer, [-2, -0.5f, 0, .5f, 2]);
        Recording.WriteHeader(writer, 44100, 5);
        var bytes = file.ToArray();
        Assert.Equal(54, bytes.Length);
        Assert.Equal(46, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(1, BitConverter.ToInt16(bytes, 22));
        Assert.Equal(44100, BitConverter.ToInt32(bytes, 24));
        Assert.Equal(10, BitConverter.ToInt32(bytes, 40));
        Assert.Equal(new short[] { -32768, -16384, 0, 16384, 32767 },
            Enumerable.Range(0, 5).Select(i => BitConverter.ToInt16(bytes, 44 + 2 * i)));
        Assert.Throws<IOException>(() => Recording.WriteHeader(writer, 48000, 0));
    }

    /// <summary>Keep the last whole sample at the recording limit.</summary>
    [Fact]
    public void LimitKeepsLastCompleteSample()
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        int count = Recording.Append(writer, Recording.Limit - 1, [.5f, .75f]);
        Assert.True(new Recording("limit", 48000, count).AtLimit);
        Assert.Equal(2, file.Length);
        Assert.Equal(16384, BitConverter.ToInt16(file.ToArray()));
    }

    /// <summary>Limit recorded frame duration to available samples.</summary>
    [Fact]
    public void FrameCountNeverExtendsPastLastSample()
    {
        var take = new Recording("test", 48000, 48000);
        Assert.Equal(29, take.Frames(new(30000, 1001)));
        Assert.Equal(30, (take with { Samples = 48048 }).Frames(new(30000, 1001)));
        Assert.Throws<ArgumentOutOfRangeException>(() => take.Frames(default));
        Assert.Throws<ArgumentOutOfRangeException>(() => (take with { Rate = 0 }).Frames(new(30, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => (take with { Samples = 0 }).Frames(new(30, 1)));
    }

    /// <summary>Avoid touching files during failed preflight.</summary>
    [Fact]
    public async Task PreflightNeverReplacesFilesOrLeavesPartialTakes()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "take.wav");
            var canceled = new CancellationToken(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Recording.Start(path, "", default, canceled));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Recording.Start(path, "", canceled, default));
            Assert.Empty(dir.GetFiles());
            await Assert.ThrowsAsync<IOException>(() => Recording.Start(path + ".ogg", "", canceled, default));
            File.WriteAllText(path, "original");
            await Assert.ThrowsAsync<IOException>(() => Recording.Start(path, "", canceled, default));
            var alternate = path + ".unique.wav";
            File.WriteAllText(alternate, "recorded");
            var error = Assert.Throws<IOException>(() => Recording.Publish(alternate, path));
            Assert.Contains(alternate, error.Message);
            Assert.Equal("recorded", File.ReadAllText(alternate));
            Assert.Equal("original", File.ReadAllText(path));
            Recording.Publish(alternate, path, new ExportReplacement(path));
            Assert.Equal("recorded", File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }
}
