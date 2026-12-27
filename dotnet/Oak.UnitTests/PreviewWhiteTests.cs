using Oak.Application;
using Quercus;
using Xunit;

public sealed class PreviewWhiteTests
{
    // Quercus encodes linear ACEScg white at 203 cd/m² on a PQ surface.
    // The 10,000 nit endpoint should survive picking and text round-trip.
    /// <summary>Check the reference white value shared with the native renderer.</summary>
    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 0.58068888, 1)]
    [InlineData(true, 1, 10000d / 203)]
    public void WhiteMatchesPreviewAbi(bool pq, float signal, double expected)
    {
        DisplayFrame frame = new(1, 1, pq, new float[] { signal, signal, signal, .75f });
        var color = EyedropperColorMath.ColorAt(frame, 0, 0);
        foreach (double channel in new[] { color.R, color.G, color.B })
            Assert.InRange(channel / expected, .99999, 1.00001);
        Assert.Equal(.75, color.A);
        Assert.True(InspectorColorMath.TryParseColor(InspectorColorMath.FormatColor(color), out var restored));
        Assert.Equal(color, restored);
    }
}
