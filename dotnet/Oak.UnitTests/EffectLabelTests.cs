using Oak.Application;
using Xunit;

public sealed class EffectLabelTests
{
    /// <summary>Preserve Rust translation keys and fallback names.</summary>
    [Fact]
    public void BuiltInLabelsUseRustNodeKeysAndMissingLabelsKeepTheirFallbacks()
    {
        var packs = new LanguagePacks([], "zh-CN");
        Assert.Equal("模糊", EffectLabels.Name(packs, "org.olivevideoeditor.Olive.blur", "Blur"));
        Assert.Equal("半径", EffectLabels.Parameter(packs, "org.olivevideoeditor.Olive.blur", "radius_in", "Radius"));
        Assert.Equal("阈值（dB）", EffectLabels.Parameter(packs,
            "org.olivevideoeditor.Olive.compressor", "threshold_db", "Threshold (dB)"));
        Assert.Equal("OFX · Test (Filter)", EffectLabels.Name(packs, "org.quercus.test-plugin", "OFX · Test (Filter)"));
        Assert.Equal("Dynamic gain", EffectLabels.Parameter(packs, "org.quercus.test-plugin", "gain", "Dynamic gain"));
        Assert.Equal("Blur", EffectLabels.Name(null, "org.olivevideoeditor.Olive.blur", "Blur"));
    }

    /// <summary>Check bundled mixer and grading translations.</summary>
    [Fact]
    public void AllAudioControlsAndLinearGradingUseTheShippedLanguagePack()
    {
        var packs = new LanguagePacks([], "zh-CN");
        foreach (string type in Quercus.AudioChain.Types)
        {
            Assert.NotEmpty(EffectLabels.Name(packs, type, ""));
            foreach (var field in Quercus.AudioChain.Controls(type))
                Assert.NotEmpty(EffectLabels.Parameter(packs, type, field.Id, ""));
        }
        const string linear = "org.olivevideoeditor.Olive.ociogradingtransformlinear";
        Assert.Equal("OCIO 调色（线性）", EffectLabels.Name(packs, linear, ""));
        Assert.Equal("对比度", EffectLabels.Parameter(packs, linear, "ocio_grading_primary_contrast", ""));
        Assert.Equal("启用黑场限幅", EffectLabels.Parameter(packs, linear, "clamp_black_enable_in", ""));
        Assert.Equal("Fallback", EffectLabels.Parameter(null, linear, "unknown", "Fallback"));
    }

    /// <summary>Resolve geometry switch labels through language resources.</summary>
    [Theory]
    [InlineData("zh-CN", "等比缩放", "裁剪后填满画面")]
    [InlineData("en-US", "Uniform Scale", "Scale to fill")]
    public void TransformAndCropSwitchesUseShippedNames(string code, string uniform, string fill)
    {
        var packs = new LanguagePacks([], code);
        Assert.Equal(uniform, EffectLabels.Parameter(packs, "org.olivevideoeditor.Olive.transform", "uniform_scale_in", ""));
        Assert.Equal(fill, EffectLabels.Parameter(packs, "org.olivevideoeditor.Olive.crop", "fill_in", ""));
    }

    /// <summary>Honor explicit third-party translations.</summary>
    [Fact]
    public void ThirdPartyLabelsUseTranslationsWhenProvided()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "test.yaml"),
                "node.test-plugin.name: 测试插件\nnode.test-plugin.input.gain: 动态增益\n");
            var packs = new LanguagePacks([root.FullName], "test");
            Assert.Equal("测试插件", EffectLabels.Name(packs, "org.quercus.test-plugin", "OFX · Test (Filter)"));
            Assert.Equal("动态增益", EffectLabels.Parameter(packs, "org.quercus.test-plugin", "gain", "Dynamic gain"));
        }
        finally { root.Delete(true); }
    }
}
