using Quercus;
using Xunit;

public class ParameterTests
{
    [Fact]
    public void ExactKeyTimes()
    {
        Assert.Equal(new Rational(0, 1), EditorSession.KeyTime(new(0, long.MaxValue)));
        Assert.Equal(new Rational(1, 2), EditorSession.KeyTime(new(3000000000, 6000000000)));
        Assert.Equal(new Rational(int.MaxValue, 1), EditorSession.KeyTime(new(int.MaxValue, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.KeyTime(default));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.KeyTime(new(-1, 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.KeyTime(new(1, long.MaxValue)));
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.KeyTime(new(long.MaxValue, 1)));
    }

    [Theory]
    [InlineData(ParameterKind.Integer, "-42")]
    [InlineData(ParameterKind.Combo, "3")]
    [InlineData(ParameterKind.Boolean, "0")]
    [InlineData(ParameterKind.Boolean, "1")]
    [InlineData(ParameterKind.Rational, "1001/30000")]
    [InlineData(ParameterKind.Float, "0.875")]
    [InlineData(ParameterKind.Color, "1 0 0.125 1")]
    [InlineData(ParameterKind.Vector2, "-1 2")]
    [InlineData(ParameterKind.Vector3, "1 2 3")]
    [InlineData(ParameterKind.Vector4, "1 2 3 4")]
    public void RoundTrip(ParameterKind kind, string text) =>
        Assert.Equal(text, ParameterValue.Format(ParameterValue.Parse(kind, text)));

    [Theory]
    [InlineData(ParameterKind.Boolean, "2")]
    [InlineData(ParameterKind.Float, "Infinity")]
    [InlineData(ParameterKind.Float, "NaN")]
    [InlineData(ParameterKind.Float, "1,234")]
    [InlineData(ParameterKind.Rational, "2")]
    [InlineData(ParameterKind.Rational, "2/0")]
    [InlineData(ParameterKind.Rational, "-9223372036854775808/1")]
    [InlineData(ParameterKind.Vector3, "1 2")]
    [InlineData(ParameterKind.Vector2, "1 2 3")]
    [InlineData(ParameterKind.Integer, "2.5")]
    public void Invalid(ParameterKind kind, string text) =>
        Assert.Throws<FormatException>(() => ParameterValue.Parse(kind, text));

    [Fact]
    public void Limits()
    {
        var pair = ParameterValue.Parse(ParameterKind.Vector2, "-2 4");
        ParameterValue.Validate(pair, [-2], [0, 4]);
        Assert.Throws<ArgumentOutOfRangeException>(() => ParameterValue.Validate(pair, [-1, 0], null));
        Assert.Throws<ArgumentOutOfRangeException>(() => ParameterValue.Validate(pair, null, [3]));
        Assert.Throws<InvalidDataException>(() => ParameterValue.Validate(pair, [0, 0, 0], null));
        Assert.Equal(.5, ParameterValue.Components(ParameterValue.Parse(ParameterKind.Rational, "1/2"))[0]);
        Assert.Equal(1, ParameterValue.Components(ParameterValue.Parse(ParameterKind.Boolean, "1"))[0]);
    }

    [Fact]
    public void Unknown() =>
        Assert.Throws<ArgumentException>(() => ParameterValue.Parse(ParameterKind.None, "0"));
}
