using System.Numerics;

namespace Quercus;

public enum VideoQualityMode
{
    Crf,
    Cqp,
    Megabits,
    Mebibytes,
}

public readonly record struct VideoQuality(VideoQualityMode Mode, double Value)
{
    private const int DefaultCrf = 18;
    private const int MaxQuantizer = 51;
    private const long AudioBitRate = 192_000;
    private const long BitsPerMebibyte = 8L * 1024 * 1024;

    /// <summary>Resolves the requested quality into the native rate-control mode
    /// (0 = bitrate, 1 = CRF, 2 = CQP), quality value, and bitrate in bit/s.</summary>
    public static (int RateControl, int Quality, long BitRate) Resolve(
        ExportPreset preset, VideoQuality? quality, Rational duration, long audioBitRate = AudioBitRate)
    {
        if (audioBitRate < 0) throw new ArgumentOutOfRangeException(nameof(audioBitRate));
        if (quality is null)
        {
            return preset switch
            {
                ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc => (1, DefaultCrf, 0L),
                ExportPreset.ProRes => (0, 0, 0L),
                ExportPreset.Wave or ExportPreset.Flac or ExportPreset.M4a => (1, DefaultCrf, 0L),
                _ => throw new ArgumentOutOfRangeException(nameof(preset))
            };
        }
        if (preset is not (ExportPreset.H264 or ExportPreset.H264Mkv or ExportPreset.Hevc))
            throw new ArgumentException("Quality is only supported for H.264 and HEVC video exports", nameof(quality));

        var option = quality.Value;
        double value = option.Value;
        if (option.Mode is not (VideoQualityMode.Crf or VideoQualityMode.Cqp or
            VideoQualityMode.Megabits or VideoQualityMode.Mebibytes))
            throw new ArgumentOutOfRangeException(nameof(quality), option.Mode, "Invalid video quality mode");
        if (double.IsNaN(value) || value < 0)
            throw new ArgumentOutOfRangeException(nameof(quality), value, "Video quality cannot be NaN or negative");
        if (double.IsPositiveInfinity(value) && option.Mode is VideoQualityMode.Megabits or VideoQualityMode.Mebibytes)
            throw new OverflowException("Video quality is too large");

        switch (option.Mode)
        {
            case VideoQualityMode.Crf:
            case VideoQualityMode.Cqp:
                if (value > MaxQuantizer || Math.Truncate(value) != value)
                    throw new ArgumentOutOfRangeException(nameof(quality), value,
                        "CRF and CQP must be integers from 0 to 51");
                return (option.Mode == VideoQualityMode.Crf ? 1 : 2, (int)value, 0L);

            case VideoQualityMode.Megabits:
            {
                var target = ToRational(value);
                BigInteger numerator = target.Numerator * 1_000_000;
                return (0, 0, RoundQuotient(numerator, target.Denominator));
            }

            case VideoQualityMode.Mebibytes:
            {
                if (duration.Numerator <= 0 || duration.Denominator <= 0)
                    throw new ArgumentOutOfRangeException(nameof(duration));
                var target = ToRational(value);
                BigInteger numerator = target.Numerator * BitsPerMebibyte * duration.Denominator;
                BigInteger denominator = target.Denominator * duration.Numerator;
                numerator -= audioBitRate * denominator;
                if (numerator <= 0)
                    throw new ArgumentOutOfRangeException(nameof(quality), value,
                        "Target size does not leave a positive video bitrate after audio");
                return (0, 0, RoundQuotient(numerator, denominator));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(quality), option.Mode, "Invalid video quality mode");
        }
    }

    /// <summary>Round a high-precision ratio using its quotient and remainder.</summary>
    private static long RoundQuotient(BigInteger numerator, BigInteger denominator)
    {
        BigInteger quotient = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
        if (remainder * 2 >= denominator) quotient += BigInteger.One;
        if (quotient <= 0) throw new ArgumentOutOfRangeException(nameof(numerator), "Video bitrate must be positive");
        if (quotient > long.MaxValue) throw new OverflowException("Video bitrate is too large");
        return (long)quotient;
    }

    // Exact binary rational representation of a finite double.
    /// <summary>Recover the exact binary rational represented by a floating-point input.</summary>
    private static (BigInteger Numerator, BigInteger Denominator) ToRational(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        bool negative = bits < 0;
        int exponent = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0x000F_FFFF_FFFF_FFFFL;
        if (exponent == 0)
        {
            if (mantissa == 0) return (BigInteger.Zero, BigInteger.One);
            exponent = 1 - 1023 - 52;
        }
        else
        {
            mantissa |= 1L << 52;
            exponent -= 1023 + 52;
        }
        BigInteger numerator = mantissa;
        if (negative) numerator = -numerator;
        return exponent >= 0
            ? (numerator << exponent, BigInteger.One)
            : (numerator, BigInteger.One << -exponent);
    }
}
