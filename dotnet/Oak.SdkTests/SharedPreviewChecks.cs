using System.Runtime.InteropServices;
using Quercus;

internal static unsafe partial class SharedPreviewChecks
{
    /// <summary>Copy shared preview data into readable test storage.</summary>
    [LibraryImport("oakpreviewcheck", EntryPoint = "check_preview")]
    private static partial int Download(int fd, ulong* info, int w, int h, float* dst);

    /// <summary>Exercise shared image presentation through the SDK.</summary>
    internal static void Run(string path)
    {
        using var editor = EditorSession.Create();
        var media = editor.Import(Path.GetFullPath(path));
        var footage = editor.MediaItems().Single();
        var sequence = editor.CreateSequence("Display check", footage.Width, footage.Height, footage.Rate);
        editor.PlaceVideo(media, 0, 0, 2);
        foreach (var (w, h) in new[] { (64, 32), (65, 33) })
        {
            var cpu = editor.RenderAsync(sequence, new(0, 1), w, h).GetAwaiter().GetResult();
            var frame = editor.RenderSharedAsync(sequence, new(0, 1), w, h).GetAwaiter().GetResult();
            using var image = frame.External ?? throw new Exception("Expected Vulkan image");
            if (frame.IsPq != cpu.IsPq || !frame.Pixels.IsEmpty) throw new Exception("Unexpected CPU fallback");
            float[] values = new float[w * h * 4];
            fixed (float* pixels = values)
            fixed (ulong* info = image.Metadata.Span)
            {
                int result = Download((int)image.File.DangerousGetHandle(), info, w, h, pixels);
                if (result != 0) throw new Exception($"Vulkan import/readback failed {result}");
            }
            if (!cpu.Pixels.Span.SequenceEqual(values) || !values.Any(v => v > 0))
                throw new Exception("Display samples differ after Vulkan import");
            Console.WriteLine($"VK_PIXELS_OK {w}x{h} PQ={frame.IsPq}");
        }
    }
}
