using System.Runtime.InteropServices;
using System.Text;

namespace Quercus;

/// <summary>Process-wide log destination. The C callback may run on any renderer thread.</summary>
public static unsafe class EngineLog
{
    private static Action<int, string>? destination;

    /// <summary>Install the managed sink for engine diagnostics.</summary>
    public static void Configure(int minimum, Action<int, string>? write)
    {
        if (Native.core_log_set_level(minimum) == 0) throw new ArgumentOutOfRangeException(nameof(minimum));
        Volatile.Write(ref destination, write);
        Native.core_log_set_sink(write == null ? null : &Receive, 0, null);
    }

    /// <summary>Copy borrowed log text while the native callback is active.</summary>
    [UnmanagedCallersOnly]
    private static void Receive(int level, byte* text, nuint count, nint unused)
    {
        try
        {
            if (text != null && count <= int.MaxValue)
                Volatile.Read(ref destination)?.Invoke(level, Encoding.UTF8.GetString(text, (int)count));
        }
        catch (Exception) { /* Never unwind through the native ABI or log recursively. */ }
    }
}
