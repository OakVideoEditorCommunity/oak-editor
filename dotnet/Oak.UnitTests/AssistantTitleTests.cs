using System.Globalization;
using Oak.Application;
using Xunit;

public sealed class AssistantTitleTests
{
    [Fact]
    public void KeepsChineseWorkTitleAndEveryRequestedTarget()
    {
        const string prompt = "请帮我把已有素材剪辑一个采访快剪，作为《大学生挑战使用openKylin一周》的预告片和片头。";

        Assert.Equal("《大学生挑战使用openKylin一周》采访快剪·预告片·片头", AssistantTitle.Summarize(prompt));
    }

    [Fact]
    public void SupportsEnglishTargetsWithoutCourtesies()
    {
        const string prompt = "Please help me turn the footage into an interview quick cut, as a trailer and intro for 《Open Source Week》. Thank you!";

        Assert.Equal("《Open Source Week》interview quick cut·trailer·intro", AssistantTitle.Summarize(prompt));
    }

    [Fact]
    public void DoesNotRepeatOverlappingTargets()
    {
        Assert.Equal("采访快剪·预告片", AssistantTitle.Summarize("麻烦做一个采访快剪和预告片，谢谢"));
    }

    [Fact]
    public void OmitsPathsWhenTargetsAreAvailable()
    {
        string title = AssistantTitle.Summarize("请把 /home/alice/private/source.mov 和 C:\\Users\\Alice\\secret.mov 剪成预告片，谢谢！");

        Assert.Equal("预告片", title);
        Assert.DoesNotContain("alice", title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", title, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OmitsPathsFromFallbackText()
    {
        Assert.Equal(
            "调整素材颜色",
            AssistantTitle.Summarize("请帮我调整 /home/alice/private/source.mov 素材颜色，谢谢"));
        Assert.Equal(
            "color grade and balance audio",
            AssistantTitle.Summarize("Please color grade C:\\Users\\Alice\\private.mov and balance audio, thank you!"));
    }

    [Fact]
    public void DoesNotTreatAPathAsAWorkTitle()
    {
        Assert.Equal("预告片", AssistantTitle.Summarize("请做成《/home/alice/private》的预告片"));
    }

    [Fact]
    public void TruncatesWithoutSplittingUnicodeTextElements()
    {
        const string emoji = "👩\u200d💻";
        string title = AssistantTitle.Summarize(new string('字', 46) + emoji + "后续内容");

        Assert.Equal(48, new StringInfo(title).LengthInTextElements);
        Assert.Contains(emoji, title);
        Assert.EndsWith("…", title);
        Assert.DoesNotContain('\uFFFD', title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ProvidesACompactFallback(string prompt)
    {
        Assert.Equal("剪辑会话", AssistantTitle.Summarize(prompt));
    }
}
