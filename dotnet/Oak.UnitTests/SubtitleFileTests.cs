using Oak.Application;
using Xunit;

public class SubtitleFileTests
{
    [Theory]
    [InlineData("a.zh.Srt", "srt")]
    [InlineData("字幕.VTT", "vtt")]
    [InlineData("a.ass", "ass")]
    public void ReadsFinalExtension(string path, string expected) =>
        Assert.Equal(expected, SubtitleFiles.Extension(path));

    [Fact]
    public void RejectsUnknown()
    {
        Assert.Throws<ArgumentException>(() => SubtitleFiles.Extension("a.srt.bak"));
        Assert.Throws<ArgumentException>(() => SubtitleFiles.Extension("srt"));
    }

    [Fact]
    public void AtomicWriteAndSizeLimit()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "字幕.srt");
            Assert.Throws<OperationCanceledException>(() => SubtitleFiles.WriteNew(path, "cancel", new(true)));
            Assert.Empty(directory.GetFiles());
            File.WriteAllText(path, "");
            Assert.Throws<InvalidDataException>(() => SubtitleFiles.Read(path));
            File.Delete(path);
            SubtitleFiles.WriteNew(path, "你好");
            Assert.Throws<IOException>(() => SubtitleFiles.WriteNew(path, "other"));
            Assert.Single(directory.GetFiles());
            Assert.Equal("你好"u8.ToArray(), SubtitleFiles.Read(path));
            using (var file = File.OpenWrite(path)) file.SetLength(16777217);
            Assert.Throws<InvalidDataException>(() => SubtitleFiles.Read(path));
        }
        finally { directory.Delete(true); }
    }
}
