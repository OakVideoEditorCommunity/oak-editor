using System.Globalization;
using System.IO;
using Oak.Application;
using Quercus;
using Xunit;

public sealed class OcioGradingComponentTests
{
    private const string Linear = "org.olivevideoeditor.Olive.ociogradingtransformlinear";
    private const string Log = "org.olivevideoeditor.Olive.OCIO_NAMESPACEgradingtransformlog";

    public static TheoryData<string, string, string> FourComponentFields => new()
    {
        { Linear, "ocio_grading_primary_contrast", "1" },
        { Linear, "ocio_grading_primary_exposure", "0" },
        { Linear, "ocio_grading_primary_offset", "0" },
        { Log, "OCIO_NAMESPACE_grading_primary_brightness", "0" },
        { Log, "OCIO_NAMESPACE_grading_primary_contrast", "1" },
        { Log, "OCIO_NAMESPACE_grading_primary_gamma", "1" },
    };

    /// <summary>Check component labels and ranges across grading modes.</summary>
    [Theory]
    [MemberData(nameof(FourComponentFields))]
    public void LinearAndLogComponentsUseMasterFirstLabelsAndDisplayLimits(
        string nodeType, string fieldId, string neutral)
    {
        Assert.Equal(new[] { "总控", "红", "绿", "蓝" }, InspectorNumericMath.ComponentLabels(fieldId, 4, true));
        Assert.Equal(new[] { "Master", "Red", "Green", "Blue" }, InspectorNumericMath.ComponentLabels(fieldId, 4, false));

        var policy = ParameterLimits.For(nodeType, fieldId);
        Assert.NotNull(policy);
        var limits = policy!.Value;
        Assert.True(double.IsFinite(limits.Minimum) && double.IsFinite(limits.Maximum));
        Assert.True(limits.Minimum <= limits.Low && limits.Low < limits.High && limits.High <= limits.Maximum);

        double value = double.Parse(neutral, CultureInfo.InvariantCulture);
        Assert.InRange(value, limits.Low, limits.High);
        var slider = InspectorNumericMath.SliderRange(fieldId, value, limits.Minimum, limits.Maximum, false, nodeType);
        Assert.NotNull(slider);
        Assert.Equal(limits.Low, slider!.Value.Minimum);
        Assert.Equal(limits.High, slider.Value.Maximum);
        Assert.True(slider.Value.Step > 0 && double.IsFinite(slider.Value.Step));
    }

    /// <summary>Keep channel constraints independent.</summary>
    [Fact]
    public void PerChannelBoundsApplyToMatchingComponentOnly()
    {
        double[] minimum = [-1, 0, 0.001, -32];
        double[] maximum = [1, 4, 4, 32];
        ParameterValue.Validate(ParameterValue.Parse(ParameterKind.Vector4, "0 0 0.1 0"), minimum, maximum);

        Assert.Throws<ArgumentOutOfRangeException>(() => ParameterValue.Validate(
            ParameterValue.Parse(ParameterKind.Vector4, "0 -0.01 0.1 0"), minimum, maximum));
        Assert.Throws<ArgumentOutOfRangeException>(() => ParameterValue.Validate(
            ParameterValue.Parse(ParameterKind.Vector4, "0 0 0.1 33"), minimum, maximum));
        Assert.Throws<InvalidDataException>(() => ParameterValue.Validate(
            ParameterValue.Parse(ParameterKind.Vector4, "0 0 0.1 0"), [0, 0], maximum));
    }

    /// <summary>Avoid imposing grading semantics on unrelated vectors.</summary>
    [Fact]
    public void NonGradingVectorsAndThirdPartyPluginsKeepExistingPolicies()
    {
        Assert.Equal(new[] { "X", "Y" }, InspectorNumericMath.ComponentLabels("scale_in", 2, true));
        Assert.Equal(new[] { "红", "绿", "蓝" }, InspectorNumericMath.ComponentLabels("wb_gain_in", 3, true));
        Assert.Null(ParameterLimits.For("com.example.ocio", "ocio_grading_primary_exposure"));
        Assert.Null(ParameterLimits.For("org.olivevideoeditor.Olive.basiclight", "ocio_grading_primary_contrast"));
    }
}
