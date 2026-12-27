using Quercus;
using Xunit;

public class StillTests
{
    /// <summary>Detect single-frame material across demuxers.</summary>
    [Theory]
    [InlineData("logo.jpg", 1, 25, true)]
    [InlineData("logo.JPEG", 2, 50, true)]
    [InlineData("movie.mp4", 1, 25, false)]
    [InlineData("animated.png", 2, 25, false)]
    [InlineData("logo.jpg", 1, 50, false)]
    public void SingleFrameIsIndependentOfDemuxer(string path, int n, int d, bool expected) =>
        Assert.Equal(expected, EditorSession.IsStill(path, new(n, d), false, new(25, 1)));

    /// <summary>Apply still duration only when image timing is absent.</summary>
    [Theory]
    [InlineData("frame.PNG", 0, false, true)]
    [InlineData("photo.JpEg", 0, false, true)]
    [InlineData("frame.jpg", 0, true, false)]
    [InlineData("animated.webp", 2, false, false)]
    [InlineData("animated.gif", 1, false, false)]
    [InlineData("video.mov", 0, false, false)]
    [InlineData("no_extension", 0, false, false)]
    public void OnlyUntimedImageFilesGetStillDuration(string path, int seconds, bool audio, bool expected) =>
        Assert.Equal(expected, EditorSession.IsStill(path, new(seconds, 1), audio));
}
