using Microsoft.Win32.SafeHandles;
using System.Text;

namespace Quercus;

internal sealed class DisplayHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Take ownership of the native display transform.</summary>
    internal DisplayHandle(nint ptr) : base(true) => SetHandle(ptr);
    /// <summary>Return the processor to Quercus exactly once.</summary>
    protected override bool ReleaseHandle()
    {
        Native.core_colorproc_release(handle);
        return true;
    }
}

/// <summary>One monitor's sRGB to device transform. Apply only to the
/// display copy after SDR tone mapping. Never modify the render cache.</summary>
public sealed unsafe class DisplayProfile : IDisposable
{
    private readonly DisplayHandle handle;
    /// <summary>Keep the display processor alive for repeated conversions.</summary>
    private DisplayProfile(DisplayHandle handle) => this.handle = handle;

    public static bool WindowsAcm => OperatingSystem.IsWindows() && Native.core_displayicc_windows_acm_active() != 0;

    /// <summary>Resolve the monitor at a physical screen point on X11, or
    /// the supplied HMONITOR on Windows. A missing fingerprint falls back
    /// to the primary profile, as in the Rust desktop viewer.</summary>
    public static string? Resolve(int x, int y, nint monitor)
    {
        const int capacity = 4096;
        byte* id = stackalloc byte[capacity];
        int count = OperatingSystem.IsWindows() && monitor != 0
            ? Native.core_displayicc_windows_monitor_fingerprint((ulong)monitor, id, capacity)
            : OperatingSystem.IsLinux() ? Native.core_displayicc_x11_monitor_fingerprint_at(x, y, id, capacity) : -1;
        byte* path = stackalloc byte[capacity];
        int length = count is > 0 and < capacity
            ? Native.core_displayicc_system_display_icc_for_monitor(id, (nuint)count, path, capacity)
            : Native.core_displayicc_system_display_icc(path, capacity);
        return length is > 0 and < capacity ? Encoding.UTF8.GetString(path, length) : null;
    }

    /// <summary>Create a display transform from a profile on disk.</summary>
    public static DisplayProfile Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') || !File.Exists(path))
            throw new ArgumentException("Select an existing ICC profile");
        var file = Encoding.UTF8.GetBytes(path);
        var source = "sRGB Encoded Rec.709 (sRGB)"u8;
        fixed (byte* src = source, profile = file)
        {
            var handle = new DisplayHandle(Native.core_colorproc_create_display_icc_bgra8(
                src, (nuint)source.Length, profile, (nuint)file.Length));
            // Quercus may return a non-null pass-through processor when
            // OCIO rejects a profile. Do not report this as a conversion.
            if (!handle.IsInvalid && Native.core_colorproc_is_valid(handle) != 0) return new(handle);
            handle.Dispose();
            throw new InvalidDataException("Cannot create the ICC display transform");
        }
    }

    /// <summary>Transform packed BGRA pixels in place while the processor is live.</summary>
    public void Apply(Span<int> bgra)
    {
        ObjectDisposedException.ThrowIf(handle.IsClosed, this);
        if (bgra.IsEmpty) return;
        fixed (int* data = bgra)
            if (Native.core_colorproc_convert_bgra8(handle, (byte*)data, bgra.Length) == 0)
                throw new InvalidOperationException("ICC conversion failed");
    }

    /// <summary>Release the profile’s native transform.</summary>
    public void Dispose() => handle.Dispose();
}
