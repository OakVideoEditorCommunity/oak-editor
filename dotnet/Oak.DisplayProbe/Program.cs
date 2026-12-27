using Avalonia.Headless;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Runtime.InteropServices;
using System.Text;

internal sealed class ProbeHost : NativeControlHost
{
    internal bool Called { get; private set; }

    /// <summary>Create the native child surface used by the display probe.</summary>
    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        Called = true;
        Console.WriteLine($"Native parent: {parent.HandleDescriptor}, nonzero={parent.Handle != 0}");
        return base.CreateNativeControlCore(parent);
    }
}

internal sealed class ProbeApp : Application
{
    /// <summary>Install the probe window once platform initialization has completed.</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Desktop lifetime required");
        var host = new ProbeHost { Width = 160, Height = 40 };
        var window = new Window
        {
            Title = "Oak · Wayland",
            Width = 360, Height = 100,
            Content = new StackPanel { Children = { new TextBlock { Text = "Oak · Avalonia NativeAOT" }, host } }
        };
        desktop.MainWindow = window;
        window.Opened += (_, _) =>
        {
            DispatcherTimer.RunOnce(() =>
            {
                var handle = window.TryGetPlatformHandle();
                Console.WriteLine($"Wayland window: {handle?.HandleDescriptor ?? "none"}, nonzero={handle?.Handle != 0 && handle != null}");
                Console.WriteLine($"NativeControlHost: size={host.Bounds.Size}, create={host.Called}");
                window.Close();
            }, TimeSpan.FromMilliseconds(750));
        };
        base.OnFrameworkInitializationCompleted();
    }
}

internal static unsafe partial class Program
{
    const string Engine = "quercus_engine";
    /// <summary>Load the default color configuration for reference measurements.</summary>
    [LibraryImport(Engine)] private static partial byte quercus_core_color_set_up_default_config();
    /// <summary>Encode relative linear light using the engine’s PQ transfer.</summary>
    [LibraryImport(Engine)] private static partial float quercus_core_colormath_pq_oetf(float x);
    /// <summary>Decode a PQ code for comparison with reference light levels.</summary>
    [LibraryImport(Engine)] private static partial float quercus_core_colormath_pq_eotf(float x);
    /// <summary>Apply the native HLG encoding curve.</summary>
    [LibraryImport(Engine)] private static partial float quercus_core_colormath_hlg_oetf(float x);
    /// <summary>Recover linear light from the HLG test signal.</summary>
    [LibraryImport(Engine)] private static partial float quercus_core_colormath_hlg_eotf(float x);
    /// <summary>Transform an output sample to the common D65 reference space.</summary>
    [LibraryImport(Engine)] private static partial byte quercus_core_colormath_output_spec_to_xyz_d65(
        float* rgba, nuint length, byte* gamut, nuint gamutLength, byte* transfer, nuint transferLength);
    /// <summary>Construct the native display processor used by the ICC probe.</summary>
    [LibraryImport(Engine)] private static partial nint quercus_core_colorproc_create_display_icc_xyz(byte* path, nuint length);
    /// <summary>Convert floating-point RGBA through the selected color processor.</summary>
    [LibraryImport(Engine)] private static partial byte quercus_core_colorproc_convert_f32_rgba(nint processor, float* rgba, long pixels);
    /// <summary>Release the native processor after the ICC check.</summary>
    [LibraryImport(Engine)] private static partial void quercus_core_colorproc_release(nint processor);

    /// <summary>Compare measured channel values within the probe tolerance.</summary>
    static void Near(float value, float reference, float tolerance = .0001f)
    {
        if (!float.IsFinite(value) || Math.Abs(value - reference) > tolerance)
            throw new InvalidDataException($"Expected {reference}, got {value}");
    }

    /// <summary>Check the primary conversion against the expected red reference.</summary>
    static void CheckRed(ReadOnlySpan<byte> gamut, float x, float y, float z)
    {
        float* rgba = stackalloc float[] { 1, 0, 0, .375f };
        fixed (byte* g = gamut, t = "srgb"u8)
            if (quercus_core_colormath_output_spec_to_xyz_d65(rgba, 4, g, (nuint)gamut.Length, t, 4) == 0)
                throw new InvalidDataException("XYZ conversion failed");
        Near(rgba[0], x);
        Near(rgba[1], y);
        Near(rgba[2], z);
        Near(rgba[3], .375f, 0);
    }

    /// <summary>Exercise a display profile through the native conversion path.</summary>
    static void CheckIcc(string path)
    {
        if (quercus_core_color_set_up_default_config() == 0) throw new InvalidDataException("OCIO initialization failed");
        var bytes = Encoding.UTF8.GetBytes(Path.GetFullPath(path));
        nint processor;
        fixed (byte* p = bytes)
            processor = quercus_core_colorproc_create_display_icc_xyz(p, (nuint)bytes.Length);
        if (processor == 0) throw new InvalidDataException("ICC processor unavailable");
        try
        {
            const int count = 1024;
            float* rgba = stackalloc float[count * 4];
            for (int i = 0; i < count; ++i)
            {
                float v = i / 1023f;
                rgba[4 * i] = .95046f * v;
                rgba[4 * i + 1] = v;
                rgba[4 * i + 2] = 1.08906f * v;
                rgba[4 * i + 3] = v;
            }
            if (quercus_core_colorproc_convert_f32_rgba(processor, rgba, count) == 0)
                throw new InvalidDataException("ICC conversion failed");
            float maxError = 0;
            for (int i = 0; i < count; ++i)
            {
                for (int c = 0; c < 3; ++c)
                {
                    float channel = rgba[4 * i + c];
                    if (!float.IsFinite(channel) || (i > 0 && channel < rgba[4 * (i - 1) + c]))
                        throw new InvalidDataException("Invalid ICC neutral ramp");
                    if (i == 0 || i == count - 1) Near(channel, i / 1023f, .01f);
                }
                float alpha = rgba[4 * i + 3];
                Near(alpha, i / 1023f, .5f / 1023);
                maxError = Math.Max(maxError, Math.Abs(alpha - i / 1023f));
            }
            if (Environment.GetEnvironmentVariable("OAK_TEST_P3_G22") == "1")
            {
                // D65 middle gray and sRGB red expressed in a P3 gamma-2.2 display profile.
                float* patches = stackalloc float[] { .47523f, .5f, .54453f, 1, .41239f, .21264f, .01933f, 1 };
                if (quercus_core_colorproc_convert_f32_rgba(processor, patches, 2) == 0)
                    throw new InvalidDataException("ICC patch conversion failed");
                for (int i = 0; i < 3; ++i) Near(patches[i], MathF.Pow(.5f, 1 / 2.2f), .002f);
                Near(patches[4], .915f, .002f);
                Near(patches[5], .213f, .002f);
                Near(patches[6], .157f, .002f);
                Console.WriteLine("P3 D65 gamma 2.2 patches passed");
            }
            Console.WriteLine($"ICC neutral ramp passed, maximum alpha error {maxError}");
        }
        finally { quercus_core_colorproc_release(processor); }
    }

    // The native test owns the top-level. Only SDR controls go through Skia.
    /// <summary>Rasterize the Avalonia UI fixture with the headless backend.</summary>
    static void WriteChrome()
    {
        AppBuilder.Configure<Application>().UseSkia().UseHarfBuzz()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var size = new PixelSize(1056, 96);
        var chrome = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(26, 29, 35)),
            Child = new TextBlock
            {
                Text = "Oak    /    Sequence viewer     ·     XR30",
                Margin = new Thickness(16, 8), Foreground = Brushes.White
            }
        };
        chrome.Measure(new Size(size.Width, size.Height));
        chrome.Arrange(new Rect(0, 0, size.Width, size.Height));
        using var target = new RenderTargetBitmap(size);
        target.Render(chrome);
        if (target.Format != PixelFormat.Bgra8888 && target.Format != PixelFormat.Rgba8888)
            throw new InvalidDataException($"Unsupported UI format {target.Format}");
        var pixels = new byte[size.Width * size.Height * 4];
        fixed (byte* data = pixels)
            target.CopyPixels(new PixelRect(size), (nint)data, pixels.Length, size.Width * 4);
        if (target.Format == PixelFormat.Rgba8888)
            for (int i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        Console.OpenStandardOutput().Write(pixels);
    }

    /// <summary>Write the selected test raster in the binary format consumed by the probe
    /// harness.</summary>
    static void WriteFrame(string mode, uint[]? decoded = null)
    {
        using var writer = new BinaryWriter(Console.OpenStandardOutput());
        for (uint y = 0; y < 32; ++y)
        for (uint x = 0; x < 1024; ++x)
        {
            // Confine the full ramp to one row. Keep the rest of the PQ frame dim.
            uint code = y == 0 ? x : x / 3;
            if (mode == "pq" && y is >= 8 and < 24 && x < 96)
            {
                float nits = x < 32 ? 100 : x < 64 ? 203 : 1000;
                code = (uint)Math.Round(quercus_core_colormath_pq_oetf(nits / 10000) * 1023);
            }
            uint rgb = code << 20 | code << 10 | code;
            if (mode == "p3" && y > 0)
                rgb = code << (int)(10 * (x / 342));
            writer.Write(0xc0000000 | (y == 0 && decoded != null ? decoded[x] : rgb));
        }
    }

    /// <summary>Translate probe failures into a process exit status.</summary>
    static int Main(string[] args)
    {
        try { return Run(args); }
        catch (InvalidDataException error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    /// <summary>Select a display or decoder probe from command-line arguments.</summary>
    static int Run(string[] args)
    {
        if (args is ["decode", var path])
        {
            DecodeRamp(path);
            return 0;
        }
        if (args is ["chrome"])
        {
            WriteChrome();
            return 0;
        }
        if (args is ["window"])
            return AppBuilder.Configure<ProbeApp>().UseWayland().UseSkia().UseHarfBuzz().StartWithClassicDesktopLifetime([]);
        if (args is ["frame", "srgb" or "p3" or "pq" or "hlg"])
        {
            WriteFrame(args[1]);
            return 0;
        }
        if (args is not ["check", _] and not ["check"])
        {
            Console.Error.WriteLine("Usage: Oak.DisplayProbe window | chrome | decode ramp.mkv | frame srgb|p3|pq|hlg | check [display.icc]");
            return 2;
        }
        CheckRed("srgb"u8, .41239f, .21264f, .01933f);
        CheckRed("displayp3"u8, .48657f, .22897f, 0);
        CheckRed("bt2020"u8, .63696f, .26270f, 0);
        foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            if (float.IsFinite(quercus_core_colormath_pq_oetf(invalid)) ||
                float.IsFinite(quercus_core_colormath_hlg_oetf(invalid)))
                throw new InvalidDataException("Non-finite input yielded an unexpected finite code");
        Near(quercus_core_colormath_pq_oetf(.01f), .5080784f);
        Near(quercus_core_colormath_pq_oetf(.1f), .751827f);
        Near(quercus_core_colormath_hlg_oetf(1f / 12), .5f);
        for (int i = 0; i < 1024; ++i)
        {
            float code = i / 1023f;
            Near(quercus_core_colormath_pq_oetf(quercus_core_colormath_pq_eotf(code)), code);
            Near(quercus_core_colormath_hlg_oetf(quercus_core_colormath_hlg_eotf(code)), code);
        }
        Console.WriteLine("RGB to XYZ and 1024 PQ/HLG round trips passed");
        if (args.Length == 2) CheckIcc(args[1]);
        else if (Environment.GetEnvironmentVariable("OAK_TEST_P3_G22") == "1")
            throw new InvalidDataException("OAK_TEST_P3_G22 requires an ICC file");
        else Console.WriteLine("SKIP: no ICC profile supplied");
        foreach (int nits in new[] { 100, 203, 1000 })
            Console.WriteLine($"PQ {nits} nit: {Math.Round(quercus_core_colormath_pq_oetf(nits / 10000f) * 1023)}");
        return 0;
    }
}
