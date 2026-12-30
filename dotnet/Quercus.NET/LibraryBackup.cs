using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Quercus;

/// <summary>Only a destination access error can be resolved by moving a private snapshot.</summary>
public sealed class BackupDestinationException(string message) : IOException(message);

public sealed unsafe partial class EditorSession
{
    // The engine invokes this synchronously on the caller's thread. Never let a
    // managed exception cross the C ABI, even if an observer rejects a report.
    private sealed class BackupState(CancellationToken cancel, IProgress<int>? progress)
    {
        internal ExceptionDispatchInfo? Failure;

        internal byte Report(int remaining)
        {
            try
            {
                if (remaining >= 0) progress?.Report(remaining);
                cancel.ThrowIfCancellationRequested();
                return 1;
            }
            catch (Exception error)
            {
                Failure = ExceptionDispatchInfo.Capture(error);
                return 0;
            }
        }
    }

    [UnmanagedCallersOnly]
    private static byte BackupProgress(nint context, int remaining) =>
        ((BackupState)GCHandle.FromIntPtr(context).Target!).Report(remaining);

    /// <summary>Copy committed pages to a private new or empty file. Discard it on failure.</summary>
    public static void BackupLibrary(string path, string target, CancellationToken cancel = default,
        IProgress<int>? remainingPages = null)
    {
        cancel.ThrowIfCancellationRequested();
        var source = Utf8.GetBytes(Path.GetFullPath(path));
        var destination = Utf8.GetBytes(Path.GetFullPath(target));
        var state = new BackupState(cancel, remainingPages);
        var handle = GCHandle.Alloc(state);
        int result;
        try
        {
            fixed (byte* from = source, to = destination)
                result = Native.storage_library_backup(from, (nuint)source.Length, to, (nuint)destination.Length,
                    &BackupProgress, GCHandle.ToIntPtr(handle));
        }
        finally { handle.Free(); }
        state.Failure?.Throw();
        if (result == 0) return;
        // Quercus reports source errors as negative codes and target errors as positive.
        if (result < 0) throw new IOException($"Cannot read the library or its WAL files: {path} (SQLite {-result})");
        string message = $"Cannot write the library backup: {target} (SQLite {result})";
        const int readOnly = 8, cannotOpen = 14;
        if ((result & 255) is readOnly or cannotOpen) throw new BackupDestinationException(message);
        throw new IOException(message);
    }
}
