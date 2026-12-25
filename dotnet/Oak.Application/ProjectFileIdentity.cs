using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Oak.Application;

// Compare open files, not path strings. Keeping the saved handle open prevents
// reuse of its inode/file index if another application deletes the directory entry.
internal static partial class ProjectFileIdentity
{
    // ReplaceFileW may open the replacement with no sharing. A metadata-only
    // handle keeps its identity alive without acquiring read/write/delete access.
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle OpenMetadata(string path, uint access, uint share,
        nint security, uint disposition, uint flags, nint template);

    // Pin the inode without a managed FileShare advisory lock. On Darwin,
    // flock and SQLite's fcntl locks can contend with one another, even
    // though the metadata handle is not itself a database reader.
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenDarwin(string path, int flags);

    public static SafeFileHandle Pin(string path)
    {
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        if (OperatingSystem.IsMacOS())
        {
            const int closeOnExec = 0x01000000;
            int fd = OpenDarwin(Path.GetFullPath(path), closeOnExec); // O_RDONLY is zero
            if (fd < 0) throw new IOException($"Cannot pin project file ({Marshal.GetLastPInvokeError()})");
            return new SafeFileHandle(fd, ownsHandle: true);
        }
        if (!OperatingSystem.IsWindows()) return File.OpenHandle(path, FileMode.Open, FileAccess.Read, share);
        const uint openExisting = 3;
        var handle = OpenMetadata(path, 0, (uint)share, 0, openExisting, 0, 0);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        throw new IOException("Cannot identify staged project");
    }

    public static bool Same(SafeFileHandle original, SafeFileHandle candidate) => Id(original) == Id(candidate);

    internal static (ulong Volume, ulong File) Id(SafeFileHandle file)
    {
        if (OperatingSystem.IsWindows())
        {
            var id = WindowsId(file);
            return (id.Volume, ((ulong)id.High << 32) | id.Low);
        }
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) return UnixId(file);
        throw new PlatformNotSupportedException();
    }

    // BY_HANDLE_FILE_INFORMATION contains thirteen 32-bit fields.
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle")]
    private static unsafe partial int Information(SafeFileHandle file, uint* result);

    private static unsafe (uint Volume, uint High, uint Low) WindowsId(SafeFileHandle file)
    {
        uint* info = stackalloc uint[13];
        if (Information(file, info) == 0 || (info[11] | info[12]) == 0)
            throw new IOException("Cannot identify project file");
        return (info[7], info[11], info[12]);
    }

    [LibraryImport("libc", EntryPoint = "fstat")]
    private static unsafe partial int Stat(SafeFileHandle file, ulong* result);

    [LibraryImport("libc", EntryPoint = "fstat$INODE64")]
    private static unsafe partial int MacIntelStat(SafeFileHandle file, ulong* result);

    private static unsafe (ulong Device, ulong Inode) UnixId(SafeFileHandle file)
    {
        // Linux x64/arm64 and Darwin inode64 have st_dev at 0 and st_ino at 8.
        // Darwin dev_t is only 32 bits. Reserve space for the entire struct stat.
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException();
        ulong* info = stackalloc ulong[64];
        bool mac = OperatingSystem.IsMacOS();
        int status = mac && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? MacIntelStat(file, info) : Stat(file, info);
        if (status != 0 || info[1] == 0) throw new IOException("Cannot identify project file");
        return (mac ? (uint)info[0] : info[0], info[1]);
    }
}
