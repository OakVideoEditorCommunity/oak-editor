using Quercus;
using Xunit;

public class AudioControlTests
{
    /// <summary>Check the audio controls exposed by the catalog.</summary>
    [Fact]
    public void AudioCatalog()
    {
        Assert.Equal(7, AudioChain.Types.Count());
        Assert.Empty(AudioChain.Controls("unknown"));
        foreach (string type in AudioChain.Types)
        {
            var fields = AudioChain.Controls(type);
            Assert.NotEmpty(fields);
            Assert.Equal(fields.Count, fields.Select(f => f.Id).Distinct().Count());
            foreach (var field in fields)
            {
                field.Validate(field.Default);
                field.Validate(field.Minimum);
                field.Validate(field.Maximum);
                foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity,
                    Math.BitDecrement(field.Minimum), Math.BitIncrement(field.Maximum) })
                    Assert.Throws<ArgumentOutOfRangeException>(() => field.Validate(value));
            }
        }
    }
}
