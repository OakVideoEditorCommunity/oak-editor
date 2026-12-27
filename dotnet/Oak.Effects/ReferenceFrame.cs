using Avalonia.Interactivity;
using SkiaSharp;
namespace OakEffects;

public sealed partial class EffectsView
{
    // Compare before display scaling and premultiplication. Never treat an
    // untested frame or a match in one channel as a composition match.
    internal static string ComparePixels(byte[] pixels, byte[] reference, int width, int height)
    {
        if (pixels.Length != checked(width * height * 4) || reference.Length != pixels.Length)
            throw new InvalidDataException("Expected full-size, straight RGBA8");
        int changed = 0, worst = 0, first = -1;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int difference = 0;
            for (int c = i; c < i + 4; c++)
                difference = Math.Max(difference, Math.Abs(pixels[c] - reference[c]));
            if (difference == 0)
                continue;
            if (first < 0)
                first = i / 4;
            changed++;
            worst = Math.Max(worst, difference);
        }
        return changed == 0 ? "Exact RGBA8 match for this frame" :
            $"{changed:N0} pixels differ · first ({first % width}, {first / width}) · maximum channel difference {worst}";
    }
    static byte[] ReadReference(string path, int width, int height)
    {
        if (path.EndsWith(".rgba", StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(path).Length != checked(width * height * 4))
                throw new InvalidDataException("Reference size mismatch");
            return File.ReadAllBytes(path);
        }
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("Unreadable PNG");
        if (codec.Info.Width != width || codec.Info.Height != height || codec.EncodedFormat != SKEncodedImageFormat.Png)
            throw new InvalidDataException("Select a matching full-size PNG");
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Cannot decode reference image");
        return bitmap.Bytes;
    }
    async void Compare(object? s, RoutedEventArgs e)
    {
        try
        {
            if (await Pick("AE frame · PNG or raw straight RGBA8", "*.png", "*.rgba") is not { } path)
                return;
            int width = vm.Width, height = vm.Height, frame = vm.Frame;
            long version = vm.Version;
            string json = vm.Json;
            var bindings = vm.Bindings;
            var (n, d) = Editor.Time(frame / vm.Fps);
            vm.Status = "Comparing full resolution…";
            string comparison = await Task.Run(() =>
            {
                var reference = ReadReference(path, width, height);
                using var renderer = Editor.Player(json, bindings);
                byte[] pixels = new byte[renderer.FrameBytes];
                renderer.Render(n, d, pixels);
                return ComparePixels(pixels, reference, width, height);
            });
            if (version == vm.Version)
                vm.Status = $"Frame {frame + 1} · {comparison}";
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }
}
