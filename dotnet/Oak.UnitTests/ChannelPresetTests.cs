using Oak.Application;
using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class ChannelPresetTests
{
    /// <summary>Match labels to the output side of the matrix.</summary>
    [Fact]
    public void MatrixLabelsMatchOutputLayout()
    {
        for (int count = 1; count <= 8; count++)
            Assert.Equal(count, ChannelPresets.OutputLabels(count).Distinct().Count());
        Assert.Equal("LFE", ChannelPresets.OutputLabels(6)[3]);
        Assert.Equal("Cs", ChannelPresets.OutputLabels(7)[4]);
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelPresets.OutputLabels(9));
    }

    /// <summary>Preserve unchanged channel layouts.</summary>
    [Theory]
    [InlineData(ChannelPreset.Mono, 1, 1)]
    [InlineData(ChannelPreset.Stereo, 2, 2)]
    [InlineData(ChannelPreset.Quad, 4, 4)]
    [InlineData(ChannelPreset.Surround51, 6, 6)]
    [InlineData(ChannelPreset.Surround71, 8, 8)]
    public void StandardPresetsAreIdentity(ChannelPreset preset, int inputs, int outputs)
    {
        var routing = ChannelPresets.Create(preset);
        Assert.Equal(inputs, routing.Inputs);
        Assert.Equal(outputs, routing.Outputs);
        Assert.False(routing.Automatic);
        Assert.Equal(ChannelPresets.Identity(inputs, outputs).Gains, routing.Gains);
    }

    /// <summary>Store each output's input gains contiguously.</summary>
    [Theory]
    [InlineData(ChannelPreset.LeftSoloDuplicate, new[] { 1d, 0, 1, 0 })]
    [InlineData(ChannelPreset.RightSoloDuplicate, new[] { 0d, 1, 0, 1 })]
    [InlineData(ChannelPreset.StereoSwap, new[] { 0d, 1, 1, 0 })]
    public void StereoPresetsUseOutputMajorRows(ChannelPreset preset, double[] expected)
    {
        var routing = ChannelPresets.Create(preset);
        Assert.Equal(2, routing.Inputs);
        Assert.Equal(2, routing.Outputs);
        Assert.Equal(expected, routing.Gains);
    }

    /// <summary>Check duplication and downmix gain factors.</summary>
    [Fact]
    public void MonoDuplicationAndAverageUseExpectedWeights()
    {
        var duplicate = ChannelPresets.Create(ChannelPreset.MonoDuplicate);
        Assert.Equal(1, duplicate.Inputs);
        Assert.Equal(2, duplicate.Outputs);
        Assert.Equal([1d, 1d], duplicate.Gains);

        var average = ChannelPresets.Create(ChannelPreset.MonoAverage);
        Assert.Equal(2, average.Inputs);
        Assert.Equal(1, average.Outputs);
        Assert.Equal([.5, .5], average.Gains);
    }

    /// <summary>Allocate all input and output combinations.</summary>
    [Fact]
    public void RectangularIdentityAndMuteHaveExactMatrixSizes()
    {
        var identity = ChannelPresets.Identity(3, 2);
        Assert.Equal([1d, 0, 0, 0, 1, 0], identity.Gains);
        Assert.Equal(new double[15], ChannelPresets.Mute(3, 5).Gains);
        Assert.Equal(64, ChannelPresets.Identity(8, 8).Gains.Length);
    }

    /// <summary>Retain shared routes when changing layout size.</summary>
    [Fact]
    public void ResizePreservesOverlapAndInitializesNewRoutes()
    {
        var original = new AudioRouting(2, 2, [.25, -.5, 2, 3], true);
        var expanded = ChannelPresets.Resize(original, 3, 3);
        Assert.True(expanded.Automatic);
        Assert.Equal([.25, -.5, 0, 2, 3, 0, 0, 0, 1], expanded.Gains);

        var reduced = ChannelPresets.Resize(expanded, 2, 1);
        Assert.Equal([.25, -.5], reduced.Gains);
    }

    /// <summary>Bound channel dimensions before allocation.</summary>
    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 9)]
    public void RejectsInvalidChannelCounts(int inputs, int outputs)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelPresets.Identity(inputs, outputs));
    }

    /// <summary>Reject nonfinite and excessive gains.</summary>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-4.01)]
    [InlineData(4.01)]
    public void ValidationRejectsInvalidGains(double gain)
    {
        var routing = new AudioRouting(1, 1, [gain], false);
        Assert.Throws<ArgumentException>(() => ChannelPresets.Validate(routing));
    }

    /// <summary>Validate signed gain limits independently of matrix shape.</summary>
    [Fact]
    public void ValidationAcceptsSignedLimitsAndRejectsWrongMatrixLength()
    {
        ChannelPresets.Validate(new(2, 1, [-4, 4], false));
        Assert.Throws<ArgumentException>(() => ChannelPresets.Validate(new(2, 2, [1], false)));
    }
}
