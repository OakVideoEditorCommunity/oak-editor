using Oak.Application;
using Xunit;

public sealed class TextClipLabelTests
{
    [Theory]
    [InlineData("zh-CN", "添加文字片段")]
    [InlineData("en-US", "Add text clip")]
    public void ToolbarAndToolsMenuNameTheSameCreationAction(string locale, string caption)
    {
        var packs = new LanguagePacks([], locale);
        Assert.Equal(caption, packs.Get("avalonia.AddTextClip", ""));
        Assert.Equal(caption, packs.Get("menu.tools.addable.title", ""));
    }
}
