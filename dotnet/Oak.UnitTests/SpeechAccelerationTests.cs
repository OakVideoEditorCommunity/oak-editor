using Oak.Application;
using Xunit;

public sealed class SpeechAccelerationTests
{
    /// <summary>Suppress installation advice when acceleration is available or inapplicable.</summary>
    [Fact]
    public void DoesNotHintOffLinuxOrWithLocalBackend()
    {
        Assert.Null(SpeechAcceleration.Hint(false, false, false, "ID=arch\n"));
        Assert.Null(SpeechAcceleration.Hint(true, false, false, "ID=arch\n"));
        Assert.Null(SpeechAcceleration.Hint(false, true, true, "ID=arch\n"));
        Assert.Null(SpeechAcceleration.Hint(true, true, true, "ID=debian\n"));
    }

    /// <summary>Select the Arch package hint for compatible systems.</summary>
    [Theory]
    [InlineData("ID=arch\n")]
    [InlineData("ID = \"arch\"\r\n")]
    [InlineData("NAME=\"EndeavourOS\"\nID=endeavouros\nID_LIKE=arch\n")]
    public void RecommendsPacmanForArchFamily(string osRelease)
    {
        string english = Assert.IsType<string>(SpeechAcceleration.Hint(false, true, false, osRelease));
        string chinese = Assert.IsType<string>(SpeechAcceleration.Hint(true, true, false, osRelease));

        Assert.Contains("CPU", english);
        Assert.Contains("sudo pacman -S ggml-vulkan", english);
        Assert.Contains("Restart Oak", english);
        Assert.Contains("CPU", chinese);
        Assert.Contains("sudo pacman -S ggml-vulkan", chinese);
        Assert.Contains("重启 Oak", chinese);
    }

    /// <summary>Select the Debian package hint for compatible systems.</summary>
    [Theory]
    [InlineData("ID=debian\n")]
    [InlineData("ID=ubuntu\nID_LIKE=debian\n")]
    [InlineData("ID='linuxmint'\r\nID_LIKE=\"debian ubuntu\"\r\n")]
    public void RecommendsDebianPackageForDebianFamily(string osRelease)
    {
        string english = Assert.IsType<string>(SpeechAcceleration.Hint(false, true, false, osRelease));
        string chinese = Assert.IsType<string>(SpeechAcceleration.Hint(true, true, false, osRelease));

        Assert.Contains("libggml-vulkan", english);
        Assert.Contains("if available", english);
        Assert.Contains("Restart Oak", english);
        Assert.Contains("libggml-vulkan", chinese);
        Assert.Contains("如可用", chinese);
        Assert.Contains("重启 Oak", chinese);
        Assert.DoesNotContain("pacman", english);
        Assert.DoesNotContain("pacman", chinese);
    }

    /// <summary>Offer distribution-independent guidance elsewhere.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("ID=fedora\n")]
    [InlineData("ID=archlinux\n")]
    [InlineData("# ID=debian\nnot an assignment\n")]
    public void GivesGenericVulkanTipForOtherDistros(string osRelease)
    {
        string english = Assert.IsType<string>(SpeechAcceleration.Hint(false, true, false, osRelease));
        string chinese = Assert.IsType<string>(SpeechAcceleration.Hint(true, true, false, osRelease));

        Assert.Contains("CPU", english);
        Assert.Contains("GGML Vulkan", english);
        Assert.Contains("Restart Oak", english);
        Assert.Contains("CPU", chinese);
        Assert.Contains("GGML Vulkan", chinese);
        Assert.Contains("重启 Oak", chinese);
        Assert.DoesNotContain("pacman", english);
        Assert.DoesNotContain("libggml-vulkan", english);
        Assert.DoesNotContain("pacman", chinese);
        Assert.DoesNotContain("libggml-vulkan", chinese);
    }

    /// <summary>Avoid disclosing filesystem details in installation hints.</summary>
    [Fact]
    public void TipsDoNotExposeHostPaths()
    {
        foreach (bool chinese in new[] { false, true })
        foreach (string osRelease in new[] { "ID=arch\n", "ID=debian\n", "ID=fedora\n" })
        {
            string tip = Assert.IsType<string>(SpeechAcceleration.Hint(chinese, true, false, osRelease));
            Assert.DoesNotContain("/usr", tip);
            Assert.DoesNotContain("/etc", tip);
        }
    }
}
