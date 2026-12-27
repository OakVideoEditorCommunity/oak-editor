using Quercus;
using Xunit;

public class GeneratorTests
{
    /// <summary>Use sequence timing for generated clip length.</summary>
    [Theory]
    [InlineData(30000, 1001, 150)]
    [InlineData(25, 1, 125)]
    [InlineData(1, 2, 3)]
    [InlineData(1, 20, 1)]
    public void DurationUsesSequenceFrames(long numerator, long denominator, long expected) =>
        Assert.Equal(expected, EditorSession.GeneratorFrames(new(numerator, denominator)));

    /// <summary>Validate generator settings before insertion.</summary>
    [Fact]
    public void RejectsInvalidGeneratorInput()
    {
        Assert.False(EditorSession.SupportsTestTone(new(1, 20)));
        Assert.True(EditorSession.SupportsTestTone(new(1, 10)));
        Assert.False(EditorSession.SupportsTestTone(default));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.GeneratorFrames(default));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.GeneratorFrames(new(1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.GeneratorType((VideoGenerator)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.WriteTestTone("", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.WriteTestTone("", 480001));
    }

    /// <summary>Check stereo frequency and protect existing output.</summary>
    [Fact]
    public void ToneIsStereoWithOneCyclePer48SamplesAndDoesNotOverwrite()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "tone.wav");
            EditorSession.WriteTestTone(path, 96);
            var bytes = File.ReadAllBytes(path);
            Assert.Throws<IOException>(() => EditorSession.WriteTestTone(path, 48));
            Assert.Equal(bytes, File.ReadAllBytes(path));
            EditorSession.WriteTestTone(path, 48, new ExportReplacement(path));
            Assert.Equal(44 + 48 * 4, new FileInfo(path).Length);
            Assert.Single(folder.GetFiles());
            Assert.Equal(44 + 96 * 4, bytes.Length);
            Assert.Equal(48000, BitConverter.ToInt32(bytes, 24));
            for (int i = 0; i < 96; i++)
            {
                var value = (short)Math.Round(3276.7 * Math.Sin(i * Math.Tau / 48));
                Assert.Equal(value, BitConverter.ToInt16(bytes, 44 + i * 4));
                Assert.Equal(value, BitConverter.ToInt16(bytes, 46 + i * 4));
            }
        }
        finally { folder.Delete(true); }
    }
}
