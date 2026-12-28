using Quercus;
using Xunit;

public class ExportPresetTests
{
    /// <summary>Match the container to the export preset.</summary>
    [Theory]
    [InlineData(ExportPreset.H264, ".mp4")]
    [InlineData(ExportPreset.Wave, ".wav")]
    [InlineData(ExportPreset.ProRes, ".mov")]
    [InlineData(ExportPreset.Hevc, ".mp4")]
    [InlineData(ExportPreset.H264Mkv, ".mkv")]
    [InlineData(ExportPreset.Flac, ".flac")]
    [InlineData(ExportPreset.M4a, ".m4a")]
    public void UsesMatchingContainer(ExportPreset preset, string extension) =>
        Assert.Equal(extension, EditorSession.ExportExtension(preset));

    /// <summary>Check numeric IDs against the native encoder contract.</summary>
    [Theory]
    [InlineData(ExportPreset.H264, 2, 1, 12)]
    [InlineData(ExportPreset.Wave, 7, 1, 13)]
    [InlineData(ExportPreset.ProRes, 4, 6, 13)]
    [InlineData(ExportPreset.Hevc, 2, 3, 12)]
    [InlineData(ExportPreset.H264Mkv, 1, 1, 12)]
    [InlineData(ExportPreset.Flac, 10, 1, 16)]
    [InlineData(ExportPreset.M4a, 14, 1, 12)]
    public void UsesQuercusFormatAndCodecIds(ExportPreset preset, int format, int videoCodec, int audioCodec) =>
        Assert.Equal((format, videoCodec, audioCodec), EditorSession.ExportCodecs(preset));

    /// <summary>Keep stored preset indexes stable.</summary>
    [Fact]
    public void EnumerationPreservesExistingPresetIndexes()
    {
        Assert.Equal(new[]
        {
            ExportPreset.H264, ExportPreset.Wave, ExportPreset.ProRes,
            ExportPreset.Hevc, ExportPreset.H264Mkv, ExportPreset.Flac, ExportPreset.M4a
        }, Enum.GetValues<ExportPreset>().Take(7));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, Enum.GetValues<ExportPreset>().Take(7).Select(preset => (int)preset));
    }

    /// <summary>Include the trailing NUL in native path capacity.</summary>
    [Fact]
    public void PathLimitCountsEncodedBytesAndReservesTheTerminator()
    {
        string path = new('字', 341);
        Assert.Equal(1023, EditorSession.ExportPath(path).Length);
        Assert.Throws<PathTooLongException>(() => EditorSession.ExportPath(path + "x"));
        Assert.Throws<PathTooLongException>(() => EditorSession.ExportPath(path + "🎬"));
        Assert.Throws<ArgumentException>(() => EditorSession.ExportPath("a\0b"));
        Assert.Throws<ArgumentException>(() => EditorSession.ExportPath(""));
    }

    /// <summary>Reject undefined presets.</summary>
    [Fact]
    public void RejectsUnknownPreset() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.ExportExtension((ExportPreset)99));
}
