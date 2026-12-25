using System.Runtime.InteropServices;

namespace Oak.Application;

/// <summary>One RGBA float frame per position. Leave space for recovery files
/// and other applications even when a preview fills a small volume.</summary>
public static partial class SequenceStorage
{
    // DriveInfo resolves a Windows drive root, which may differ from the
    // actual volume for a mounted folder or a UNC project directory.
    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW",
        StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial int GetFreeSpace(string directory, out ulong available, ulong* total, ulong* free);

    public static unsafe long Available(string directory)
    {
        if (!OperatingSystem.IsWindows()) return new DriveInfo(directory).AvailableFreeSpace;
        if (GetFreeSpace(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar,
            out ulong bytes, null, null) == 0)
            throw new IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()).Message);
        return (long)Math.Min(bytes, long.MaxValue);
    }

    public const long Reserve = 512L << 20;
    public static long Bytes(long frames, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return checked(frames * width * height * 4 * sizeof(float));
    }

    public static bool Fits(long bytes, long free) => bytes > 0 && free >= Reserve && bytes <= free - Reserve;
}
