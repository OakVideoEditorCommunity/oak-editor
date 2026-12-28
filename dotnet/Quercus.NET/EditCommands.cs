using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace Quercus;

public sealed class EditException(int code, string message) : InvalidOperationException(message)
{
    // Even a negative status can follow a committed edit. Resync instead of retrying.
    public int Status { get; } = code;
}

public readonly record struct EditNotice(uint Operation, long Revision);

/// <summary>Read notices on the editor thread. Native code owns the queue handle until final drop.</summary>
public sealed unsafe class EditSubscription : IDisposable
{
    private readonly ConcurrentQueue<EditNotice> pending = new();
    private readonly SessionHandle session;
    private readonly int owner = Environment.CurrentManagedThreadId;
    private ulong id;

    /// <summary>Keep the native edit callback registered for the subscription lifetime.</summary>
    internal EditSubscription(SessionHandle session)
    {
        this.session = session;
        var handle = GCHandle.Alloc(pending);
        try
        {
            id = Native.editor_edit_subscribe(session, &Notify, GCHandle.ToIntPtr(handle), &Drop);
            if (id == 0) throw new InvalidOperationException("Cannot subscribe");
        }
        finally { if (id == 0) handle.Free(); }
    }

    /// <summary>Receive a native edit notification without letting managed exceptions cross the
    /// ABI.</summary>
    [UnmanagedCallersOnly]
    private static void Notify(nint token, uint op, long revision)
    {
        // No UI, application callback, or editor calls on the notifying thread.
        var queue = (ConcurrentQueue<EditNotice>)GCHandle.FromIntPtr(token).Target!;
        queue.Enqueue(new(op, revision));
    }

    /// <summary>Release callback state when native notification delivery ends.</summary>
    [UnmanagedCallersOnly]
    private static void Drop(nint token) => GCHandle.FromIntPtr(token).Free();

    /// <summary>Consume a pending notification without blocking the editor.</summary>
    public bool TryRead(out EditNotice notice) => pending.TryDequeue(out notice);

    /// <summary>Unsubscribe before releasing the managed callback owner.</summary>
    public void Dispose()
    {
        if (owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Wrong thread");
        if (id != 0 && !session.IsClosed && Native.editor_edit_unsubscribe(session, id) == 0)
            throw new InvalidOperationException("Unable to unsubscribe");
        id = 0;
    }
}

public sealed unsafe partial class EditorSession
{
    /// <summary>Attach a managed consumer to the edit notification stream.</summary>
    public EditSubscription Subscribe()
    {
        CheckAccess();
        return new(session);
    }

    /// <summary>Submit one typed command and translate the native outcome to an edit result.</summary>
    private QuercusEditResult RunEdit(EditOperation op, QuercusEditParams parameters, string text)
    {
        CheckAccess();
        if (op is EditOperation.CreateSequence or EditOperation.CreateSequenceFromFootage or EditOperation.CreateFolder or EditOperation.ImportFootage
            or EditOperation.MarkerAdd or EditOperation.CreateMulticamSequence)
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var bytes = Utf8.GetBytes(text);
        Span<byte> error = stackalloc byte[1024];
        error.Clear();
        fixed (byte* data = bytes, message = error)
        {
            if (op is EditOperation.Connect or EditOperation.Disconnect)
            {
                parameters.input_id = (nint)data;
                parameters.input_id_len = (nuint)bytes.Length;
            }
            else if (op is EditOperation.LinkProxy or EditOperation.ImportFootage or EditOperation.EffectInsert or EditOperation.CreateNode)
            {
                parameters.path = (nint)data;
                parameters.path_len = (nuint)bytes.Length;
            }
            else
            {
                parameters.name = (nint)data;
                parameters.name_len = (nuint)bytes.Length;
            }
            QuercusEditResult result = default;
            int code = Native.editor_edit(session, (uint)op, &parameters, &result, message, (nuint)error.Length);
            if (code != 0)
            {
                int length = error.IndexOf((byte)0);
                var reason = Encoding.UTF8.GetString(length < 0 ? error : error[..length]);
                throw new EditException(code, $"{op} failed ({code}) {reason}");
            }
            if ((op is EditOperation.CreateNode or EditOperation.AddTrack or EditOperation.CreateSequence or EditOperation.CreateSequenceFromFootage or EditOperation.CreateFolder or EditOperation.ImportFootage or EditOperation.PlaceFootageClip or EditOperation.CreateTextFootage or EditOperation.PlaceTextClip or EditOperation.PlaceGeneratorClip or EditOperation.CreateAdjustmentLayer) && Native.node_id_is_valid(result.primary) == 0)
                throw new InvalidDataException("Command returned an invalid node");
            return result;
        }
    }

    /// <summary>Create a project folder and return its node identity.</summary>
    public ulong CreateFolder(string name) => RunEdit(EditOperation.CreateFolder, default, name).primary;

    /// <summary>Import footage and return its new bin ID.</summary>
    public ulong Import(string path) =>
        RunEdit(EditOperation.ImportFootage, default, Path.GetFullPath(path)).primary;

    /// <summary>Derive the initial sequence format from a selected source.</summary>
    public ulong CreateSequenceFromFootage(ulong footage, string name) =>
        RunEdit(EditOperation.CreateSequenceFromFootage, new() { a = footage }, name).primary;

    /// <summary>Create a sequence with an explicit frame rate, raster and field order.</summary>
    public ulong CreateSequence(string name, int width, int height, Rational frameRate, bool interlaced = false)
    {
        ValidateFormat(width, height, frameRate);
        return RunEdit(EditOperation.CreateSequence, new()
        {
            kind = 1, a = (ulong)width, b = (ulong)height, rate = frameRate,
            enabled = interlaced ? (byte)1 : (byte)0
        }, name).primary;
    }

    /// <summary>Check the raster and rational rate before entering native code.</summary>
    private static void ValidateFormat(int width, int height, Rational rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate.Numerator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate.Denominator);
    }

    /// <summary>Apply format changes to a sequence identified by its existing ID.</summary>
    public void SetSequenceProperties(Sequence sequence)
    {
        ValidateFormat(sequence.Width, sequence.Height, sequence.FrameRate);
        RunEdit(EditOperation.SetSequenceParameters, new()
        {
            a = sequence.Id, b = (ulong)sequence.Width, c = (ulong)sequence.Height,
            rate = sequence.FrameRate, enabled = sequence.Interlaced ? (byte)1 : (byte)0
        }, sequence.Name);
    }

    /// <summary>Place only video on the current sequence. Times are frame indices, end exclusive.</summary>
    public ulong PlaceVideo(ulong footage, nuint track, long start, long end, long sourceStart = 0)
    {
        if (start < 0 || end <= start || sourceStart < 0) throw new ArgumentException("Invalid clip range");
        return RunEdit(EditOperation.PlaceFootageClip, new()
        {
            a = footage, kind = 0, track_index = track, in_ts = start, out_ts = end, media_in_ts = sourceStart
        }, "").primary;
    }

    /// <summary>Retrieve the full source path using the native UTF-8 length query.</summary>
    public string FootagePath(ulong id)
    {
        CheckAccess();
        int length = Native.footage_filename(project, id, null, 0);
        if (length <= 0) throw new InvalidDataException("No footage path");
        byte[] data = new byte[checked(length + 1)];
        fixed (byte* p = data)
            if (Native.footage_filename(project, id, p, (nuint)data.Length) != length)
                throw new InvalidDataException("Footage path changed");
        return Utf8.GetString(data, 0, length);
    }
}

/// <summary>Quercus has a process-wide history. Switch projects only at an explicit history boundary.</summary>
public static unsafe class EditHistory
{
    public static bool CanUndo => Native.undo_can_undo() != 0;
    public static bool CanRedo => Native.undo_can_redo() != 0;
    /// <summary>Distinguish valid nonnegative history positions from failure sentinels.</summary>
    private static long Check(long value) => value >= 0 ? value : throw new InvalidOperationException("History unavailable");
    public static long Position => Check(Native.undo_index());
    public static long Count => Check(Native.undo_count());
    /// <summary>Revert the current history command and surface native refusal.</summary>
    public static void Undo()
    {
        if (Native.undo_undo() == 0) throw new InvalidOperationException("Undo failed");
    }
    /// <summary>Replay the next command or report an unavailable redo.</summary>
    public static void Redo()
    {
        if (Native.undo_redo() == 0) throw new InvalidOperationException("Redo failed");
    }
    /// <summary>Discard history when leaving its owning document.</summary>
    public static void Clear()
    {
        if (Native.undo_clear() == 0) throw new InvalidOperationException("Cannot clear history");
    }
    /// <summary>Retrieve a history label using the byte count advertised by the native command.</summary>
    public static string Name(long row)
    {
        int len = Native.undo_command_name(row, null, 0);
        if (len < 0) throw new ArgumentOutOfRangeException(nameof(row));
        byte[] data = new byte[checked(len + 1)];
        fixed (byte* p = data)
            if (Native.undo_command_name(row, p, (nuint)data.Length) != len)
                throw new InvalidOperationException("History changed");
        return Encoding.UTF8.GetString(data, 0, len);
    }
}
