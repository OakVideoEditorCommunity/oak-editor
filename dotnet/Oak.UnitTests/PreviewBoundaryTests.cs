using Oak.Application;
using Quercus;
using Xunit;

public sealed class PreviewBoundaryTests
{
    /// <summary>Reject nonfinite pointer and viewport geometry.</summary>
    [Theory]
    [InlineData(double.NaN, 20, 200, 100, 20, 10)]
    [InlineData(double.PositiveInfinity, 20, 200, 100, 20, 10)]
    [InlineData(double.NegativeInfinity, 20, 200, 100, 20, 10)]
    [InlineData(20, double.NaN, 200, 100, 20, 10)]
    [InlineData(20, double.PositiveInfinity, 200, 100, 20, 10)]
    [InlineData(20, double.NegativeInfinity, 200, 100, 20, 10)]
    [InlineData(20, 20, double.NaN, 100, 20, 10)]
    [InlineData(20, 20, double.PositiveInfinity, 100, 20, 10)]
    [InlineData(20, 20, double.NegativeInfinity, 100, 20, 10)]
    [InlineData(20, 20, 200, double.NaN, 20, 10)]
    [InlineData(20, 20, 200, double.PositiveInfinity, 20, 10)]
    [InlineData(20, 20, 200, double.NegativeInfinity, 20, 10)]
    public void TryPixelRejectsNonFiniteGeometry(double x, double y, double width, double height,
        int pixelWidth, int pixelHeight)
    {
        Assert.False(EyedropperColorMath.TryPixel(x, y, width, height, pixelWidth, pixelHeight,
            out int column, out int row));
        Assert.Equal(0, column);
        Assert.Equal(0, row);
    }

    /// <summary>Require positive raster and viewport sizes.</summary>
    [Theory]
    [InlineData(20, 20, 0, 100, 20, 10)]
    [InlineData(20, 20, -1, 100, 20, 10)]
    [InlineData(20, 20, 200, 0, 20, 10)]
    [InlineData(20, 20, 200, -1, 20, 10)]
    [InlineData(20, 20, 200, 100, 0, 10)]
    [InlineData(20, 20, 200, 100, -1, 10)]
    [InlineData(20, 20, 200, 100, 20, 0)]
    [InlineData(20, 20, 200, 100, 20, -1)]
    public void TryPixelRejectsNonPositiveSizes(double x, double y, double width, double height,
        int pixelWidth, int pixelHeight)
    {
        Assert.False(EyedropperColorMath.TryPixel(x, y, width, height, pixelWidth, pixelHeight,
            out int column, out int row));
        Assert.Equal(0, column);
        Assert.Equal(0, row);
    }

    /// <summary>Use half-open pixel bounds.</summary>
    [Fact]
    public void TryPixelRejectsNegativeCoordinatesAndExactFarEdge()
    {
        Assert.False(EyedropperColorMath.TryPixel(-.01, 20, 200, 100, 20, 10, out _, out _));
        Assert.False(EyedropperColorMath.TryPixel(20, -.01, 200, 100, 20, 10, out _, out _));
        Assert.False(EyedropperColorMath.TryPixel(200, 20, 200, 100, 20, 10, out _, out _));
        Assert.False(EyedropperColorMath.TryPixel(20, 100, 200, 100, 20, 10, out _, out _));
    }

    /// <summary>Identify the coordinate responsible for a failed sample.</summary>
    [Fact]
    public void ColorAtRejectsOutOfRangeCoordinatesWithTheOffendingParameter()
    {
        var frame = new DisplayFrame(2, 2, false, new float[16]);

        Assert.Equal("column", Assert.Throws<ArgumentOutOfRangeException>(
            () => EyedropperColorMath.ColorAt(frame, -1, 0)).ParamName);
        Assert.Equal("column", Assert.Throws<ArgumentOutOfRangeException>(
            () => EyedropperColorMath.ColorAt(frame, 2, 0)).ParamName);
        Assert.Equal("row", Assert.Throws<ArgumentOutOfRangeException>(
            () => EyedropperColorMath.ColorAt(frame, 0, -1)).ParamName);
        Assert.Equal("row", Assert.Throws<ArgumentOutOfRangeException>(
            () => EyedropperColorMath.ColorAt(frame, 0, 2)).ParamName);
    }

    /// <summary>Require complete RGBA groups.</summary>
    [Theory]
    [InlineData(1, 1, 3)]
    [InlineData(2, 1, 5)]
    public void ColorAtRejectsPixelBuffersNotDivisibleByFour(int width, int height, int length)
    {
        var frame = new DisplayFrame(width, height, false, new float[length]);
        Assert.Equal("row", Assert.Throws<ArgumentOutOfRangeException>(
            () => EyedropperColorMath.ColorAt(frame, 0, 0)).ParamName);
    }

    /// <summary>Check pixel count against the declared raster.</summary>
    [Theory]
    [InlineData(2, 1, 4)]
    [InlineData(1, 2, 4)]
    [InlineData(2, 2, 4)]
    [InlineData(1, 1, 0)]
    public void ColorAtRejectsPixelBuffersWhoseLengthDoesNotMatchDimensions(int width, int height,
        int length)
    {
        var frame = new DisplayFrame(width, height, false, new float[length]);
        Assert.Equal("row", Assert.Throws<ArgumentOutOfRangeException>(
            () => EyedropperColorMath.ColorAt(frame, 0, 0)).ParamName);
    }

    /// <summary>Sanitize invalid SDR channels before conversion.</summary>
    [Theory]
    [InlineData(double.NaN, 0, 0)]
    [InlineData(0, double.PositiveInfinity, 0)]
    [InlineData(0, 0, double.NegativeInfinity)]
    [InlineData(double.NegativeInfinity, double.NaN, double.PositiveInfinity)]
    public void SdrSrgbTreatsNonFiniteComponentsAsZero(double r, double g, double b)
    {
        Assert.Equal(EyedropperColorMath.SdrSrgbToAcesCg(0, 0, 0, .5),
            EyedropperColorMath.SdrSrgbToAcesCg(r, g, b, .5));
    }

    /// <summary>Sanitize invalid PQ channels before conversion.</summary>
    [Theory]
    [InlineData(double.NaN, 0, 0)]
    [InlineData(0, double.PositiveInfinity, 0)]
    [InlineData(0, 0, double.NegativeInfinity)]
    [InlineData(double.NegativeInfinity, double.NaN, double.PositiveInfinity)]
    public void PqBt2020TreatsNonFiniteComponentsAsZero(double r, double g, double b)
    {
        Assert.Equal(EyedropperColorMath.PqBt2020ToAcesCg(0, 0, 0, .25),
            EyedropperColorMath.PqBt2020ToAcesCg(r, g, b, .25));
    }

    /// <summary>Clamp finite components before applying transfer functions.</summary>
    [Fact]
    public void TransferFunctionsClampFiniteComponentsToUnitRange()
    {
        Assert.Equal(EyedropperColorMath.SdrSrgbToAcesCg(0, 1, 0),
            EyedropperColorMath.SdrSrgbToAcesCg(-1, 2, -3));
        Assert.Equal(EyedropperColorMath.SdrSrgbToAcesCg(0, 1, 0),
            EyedropperColorMath.SdrSrgbToAcesCg(double.MinValue, double.MaxValue, -double.Epsilon));
        Assert.Equal(EyedropperColorMath.PqBt2020ToAcesCg(0, 1, 0),
            EyedropperColorMath.PqBt2020ToAcesCg(-1, 2, -3));
    }

    /// <summary>Use the neutral fallback for invalid frame samples.</summary>
    [Fact]
    public void DisplayFrameNonFinitePixelsProduceTheZeroFallback()
    {
        var sdr = new DisplayFrame(1, 1, false,
            new float[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, .25f });
        Assert.Equal(EyedropperColorMath.SdrSrgbToAcesCg(0, 0, 0, .25),
            EyedropperColorMath.ColorAt(sdr, 0, 0));

        var pq = new DisplayFrame(1, 1, true,
            new float[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, .75f });
        Assert.Equal(EyedropperColorMath.PqBt2020ToAcesCg(0, 0, 0, .75),
            EyedropperColorMath.ColorAt(pq, 0, 0));
    }

    /// <summary>Reject invalid clock readings.</summary>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-1)]
    public void SampleRejectsInvalidElapsedSeconds(double elapsedSeconds)
    {
        var meter = new ViewerPresentation();
        Assert.Equal("elapsedSeconds", Assert.Throws<ArgumentOutOfRangeException>(
            () => meter.Sample(1, 1, elapsedSeconds)).ParamName);
    }

    /// <summary>Discard samples from a previous clock epoch.</summary>
    [Fact]
    public void RewindingElapsedTimeResetsTheMeasurementWindow()
    {
        var meter = new ViewerPresentation();
        ViewerFpsReading? reading = null;
        for (int i = 0; i <= 60; i++)
            reading = meter.Sample(i + 1, i + 1, i / 60d);
        Assert.NotNull(reading);
        Assert.NotNull(meter.Reading);

        ViewerFpsReading? rewound = meter.Sample(100, 100, .5);
        Assert.Null(rewound);
        Assert.Null(meter.Reading);
    }

    /// <summary>Retain the last result between refreshes.</summary>
    [Fact]
    public void CachedReadingIsReturnedUntilTheRefreshIntervalElapses()
    {
        var meter = new ViewerPresentation();
        ViewerFpsReading? reading = null;
        for (int i = 0; i <= 60; i++)
            reading = meter.Sample(i + 1, i + 1, i / 60d);
        Assert.NotNull(reading);

        ViewerFpsReading? cached = meter.Sample(200, 200, 1.05);
        Assert.Equal(reading, cached);
        Assert.Equal(reading, meter.Reading);
    }

    /// <summary>Wait for a meaningful measurement interval.</summary>
    [Fact]
    public void DoesNotReportRateBeforeTheMinimumSpan()
    {
        var meter = new ViewerPresentation();
        Assert.Null(meter.Sample(1, 1, 0));
        Assert.Null(meter.Sample(2, 2, .125));
        Assert.Null(meter.Sample(3, 3, .25));
        Assert.Null(meter.Reading);

        ViewerFpsReading? reading = meter.Sample(4, 4, .5);
        Assert.NotNull(reading);
        Assert.Equal(ViewerFpsSource.PresentationFeedback, reading!.Value.Source);
        Assert.Equal(16d / 3, reading.Value.FramesPerSecond, 10);
    }

    /// <summary>Use delivery counts until presentation feedback is sufficient.</summary>
    [Fact]
    public void FallsBackToDeliveredWhenPresentationHasTooFewSamples()
    {
        var meter = new ViewerPresentation();
        Assert.Null(meter.Sample(1, 1, 0));
        Assert.Null(meter.Sample(1, 2, .25));
        Assert.Null(meter.Reading);

        ViewerFpsReading? reading = meter.Sample(1, 3, .5);
        Assert.NotNull(reading);
        Assert.Equal(ViewerFpsSource.DeliveredFrames, reading!.Value.Source);
        Assert.Equal(4d, reading.Value.FramesPerSecond, 10);
    }

    /// <summary>Stop relying on old presentation samples.</summary>
    [Fact]
    public void FallsBackToDeliveredWhenPresentationFeedbackGoesStale()
    {
        var meter = new ViewerPresentation();
        ViewerFpsReading? reading = null;
        for (int i = 0; i <= 240; i++)
        {
            long presentationTag = i <= 60 ? 1 + i / 2 : 31;
            reading = meter.Sample(presentationTag, 1 + i, i / 60d);
        }

        Assert.NotNull(reading);
        Assert.Equal(ViewerFpsSource.DeliveredFrames, reading!.Value.Source);
        Assert.InRange(reading.Value.FramesPerSecond, 55d, 65d);
    }
}
