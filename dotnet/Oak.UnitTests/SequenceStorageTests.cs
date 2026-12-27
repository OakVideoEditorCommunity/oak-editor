using Oak.Application;
using Xunit;

public class SequenceStorageTests
{
    /// <summary>Preserve offsets beyond the signed 32-bit range.</summary>
    [Fact]
    public void LongSequencesUse64BitOffsets()
    {
        Assert.True(SequenceStorage.Available(Path.GetTempPath()) >= 0);
        long bytes = SequenceStorage.Bytes(1800, 640, 360);
        Assert.Equal(6_635_520_000L, bytes);
        Assert.True(SequenceStorage.Fits(bytes, bytes + SequenceStorage.Reserve));
        Assert.False(SequenceStorage.Fits(bytes, bytes + SequenceStorage.Reserve - 1));
        Assert.False(SequenceStorage.Fits(1, 0));
        Assert.False(SequenceStorage.Fits(0, long.MaxValue));
        Assert.False(SequenceStorage.Fits(long.MaxValue, long.MaxValue));
        Assert.Throws<OverflowException>(() => SequenceStorage.Bytes(long.MaxValue, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => SequenceStorage.Bytes(0, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => SequenceStorage.Bytes(1, 0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => SequenceStorage.Bytes(1, 2, -1));
    }
}
