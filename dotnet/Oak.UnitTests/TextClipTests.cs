using Quercus;
using Xunit;

public class TextClipTests
{
    /// <summary>Reject unsupported title contents.</summary>
    [Theory]
    [InlineData("  ")]
    [InlineData("x\0y")]
    [InlineData("")]
    public void RejectsInvalidText(string text) =>
        Assert.Throws<ArgumentException>(() => EditorSession.CheckTitle(text));

    /// <summary>Validate title start and duration.</summary>
    [Theory]
    [InlineData(-1, 2)]
    [InlineData(0, 0)]
    [InlineData(4, 3)]
    [InlineData(1, 2147483648)]
    public void RejectsInvalidRange(long start, long end) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleRange(new(30, 1), start, end));

    /// <summary>Check available space on both sides.</summary>
    [Fact]
    public void ChecksBothGaps()
    {
        Rational rate = new(30000, 1001);
        ClipMove.Span left = new(1, 1, 0, 1, false, true);
        ClipMove.Span right = new(2, 1, 3000000, 3000030, false, true);
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleGaps([left], rate, 3000000, 3000030));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleGaps([right], rate, 0, 1));
        EditorSession.CheckTitleGaps([left, right], rate, 1, 30000);
        EditorSession.CheckTitleGaps([left], rate, 5, 30);
    }

    /// <summary>Require a usable sequence clock.</summary>
    [Fact]
    public void ChecksClock()
    {
        EditorSession.CheckTitle("a\n标题");
        EditorSession.CheckTitleRange(new(30000, 1001), 0, 1);
        EditorSession.CheckTitleRange(new(30000, 1001), 0, 3000000);
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleRange(new(30000, 1001), 0, 3000001));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleRange(new(30000, 1001), 3000001, 3000030));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleRange(new(30000, 1001), 1, 3000000));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleRange(default, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.CheckTitleRange(new(1, long.MaxValue), 0, 2));
    }
}
