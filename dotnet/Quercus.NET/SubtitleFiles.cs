using System.Text;
using System.Text.Json.Nodes;

namespace Quercus;

public sealed partial class Captions
{
    /// <summary>Preview the subtitle import against the selected sequence before committing it.</summary>
    public (Captions Document, string[] Warnings) PreviewSubtitles(byte[] data, string extension,
        Rational rate, int target = -1, string language = "und", long offset = 0)
    {
        ArgumentNullException.ThrowIfNull(data);
        var result = Interchange(data, extension, rate, target, 0, 0, language, offset);
        return (new(result["document"]!), result["warnings"]!.AsArray().Select(n => (string)n!).ToArray());
    }

    /// <summary>Produce an external subtitle representation from the sequence captions.</summary>
    public string SerializeSubtitles(int track, string extension, Sequence sequence)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(track);
        return (string)Interchange(null, extension, sequence.FrameRate, track, sequence.Width, sequence.Height)["text"]!;
    }

    /// <summary>Bridge subtitle bytes and the native interchange format.</summary>
    private unsafe JsonNode Interchange(byte[]? data, string extension, Rational rate, int track, int width, int height,
        string language = "und", long offset = 0)
    {
        var doc = Encode();
        var tag = Encoding.UTF8.GetBytes(language);
        var ext = Encoding.UTF8.GetBytes(extension);
        int num = checked((int)rate.Denominator), den = checked((int)rate.Numerator);
        byte[] output = [];
        fixed (byte* d = doc, e = ext, input = data, lang = tag)
        {
            while (true)
            {
                int count;
                fixed (byte* buf = output)
                    count = data == null
                        ? Native.editor_serialize_subtitles_v1(d, (nuint)doc.Length, (nuint)track, e, (nuint)ext.Length,
                            num, den, checked((uint)width), checked((uint)height), buf, (nuint)output.Length)
                        : Native.editor_preview_subtitles_v2(d, (nuint)doc.Length, input, (nuint)data.Length, e,
                            (nuint)ext.Length, num, den, track, lang, (nuint)tag.Length, offset, buf, (nuint)output.Length);
                if (count < 0) throw new InvalidDataException("Subtitle output too large");
                if (count >= output.Length)
                {
                    output = new byte[checked(count + 1)];
                    continue;
                }
                var result = JsonNode.Parse(output.AsSpan(0, count))!;
                if (result["error"] is { } error) throw new InvalidDataException((string)error!);
                return result;
            }
        }
    }
}
