using Microsoft.Win32.SafeHandles;
using System.Text;

namespace Quercus;

internal sealed class SessionHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal SessionHandle(nint address) : base(true) => SetHandle(address);
    protected override bool ReleaseHandle()
    {
        Native.editor_release(handle);
        return true;
    }
}

internal sealed class ProjectHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProjectHandle(nint address) : base(true) => SetHandle(address);
    protected override bool ReleaseHandle()
    {
        Native.project_release(handle);
        return true;
    }
}

public readonly record struct Sequence(ulong Id, string Name, int Width, int Height, Rational FrameRate, bool Interlaced = false);

/// <summary>Single-threaded editing session. Dispose on the creating thread.</summary>
public sealed unsafe partial class EditorSession : IDisposable
{
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly SessionHandle session;
    private readonly ProjectHandle project;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public int VersionInfo { get; }

    private EditorSession(nint address, int versionInfo)
    {
        if (address == 0) throw new InvalidDataException($"Cannot open project ({versionInfo})");
        VersionInfo = versionInfo;
        session = new(address);
        Native.render_textengine_install();
        project = new(Native.editor_project(session));
        if (project.IsInvalid)
        {
            session.Dispose();
            throw new InvalidOperationException("Missing editor project");
        }
        try
        {
            // The initial workspace can open without going through ProjectSwitch.
            // OCIO nodes pass their input through when no processor is available.
            // Bootstrap once, preserving an explicitly configured active session.
            if (ColorGeneration == 0)
                lock (renderLock)
                    if (ColorGeneration == 0) ResetColorConfig();
            NormalizeWorkingColorSpace();
        }
        catch
        {
            project.Dispose();
            session.Dispose();
            throw;
        }
    }

    private void NormalizeWorkingColorSpace()
    {
        string working = Utf8.GetString(ColorSetting("workingcolorspace"u8, "acescg"u8)).ToLowerInvariant();
        if (working is not ("legacy" or "srgb" or "srgb_legacy")) return;
        fixed (byte* value = "acescg"u8)
        lock (renderLock)
        {
            if (Native.project_set_working_color_space(project, value, (nuint)"acescg"u8.Length) == 0)
                throw new InvalidDataException("Cannot normalize working color space");
        }
    }

    public static EditorSession Create() => new(Native.editor_new(), 0);

    public static EditorSession Open(string path)
    {
        var bytes = Utf8.GetBytes(Path.GetFullPath(path));
        int version = 0;
        fixed (byte* p = bytes)
        {
            nint address = Native.editor_open(p, (nuint)bytes.Length, &version);
            return new(address, version);
        }
    }

    private void CheckThread()
    {
        if (owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Access from another thread");
    }

    private void CheckAccess()
    {
        CheckThread();
        ObjectDisposedException.ThrowIf(session.IsClosed, this);
    }

    public void Dispose()
    {
        CheckThread();
        overlay?.Dispose();
        project.Dispose();
        session.Dispose();
    }

    public void Save(string path)
    {
        CheckAccess();
        var bytes = Utf8.GetBytes(Path.GetFullPath(path));
        fixed (byte* p = bytes)
        {
            int code = Native.editor_save(session, p, (nuint)bytes.Length, 0);
            if (code != 0) throw new IOException($"Cannot save project ({code})");
        }
    }

    public ulong CreateSequence(string name) =>
        RunEdit(EditOperation.CreateSequence, default, name).primary;

    public void SelectSequence(ulong id)
    {
        CheckAccess();
        if (Native.editor_set_current_sequence(session, id) == 0)
            throw new ArgumentException("Cannot select sequence", nameof(id));
    }

    public ulong? CurrentSequence
    {
        get
        {
            CheckAccess();
            var id = Native.editor_current_sequence(session);
            return Native.node_id_is_valid(id) != 0 ? id : null;
        }
    }

    public void SetVideoFormat(ulong id, int width, int height, int numerator, int denominator)
    {
        CheckAccess();
        int w, h;
        bool hasVideo = Native.sequence_geometry(project, id, &w, &h) != 0;
        // A sequence with no video stream can acquire one through this command.
        // The engine validates the target type before changing the label.
        SetSequenceProperties(new(id, NodeLabel(id), width, height,
            new Rational(numerator, denominator), hasVideo && IsInterlaced(id)));
    }

    private bool IsInterlaced(ulong id) => Native.sequence_interlaced(project, id) switch
    {
        0 => false,
        1 => true,
        _ => throw new InvalidDataException("Missing scan mode")
    };

    private string NodeLabel(ulong id)
    {
        int length = Native.node_label(project, id, null, 0);
        if (length < 0) throw new InvalidDataException("Missing node label");
        var bytes = new byte[checked(length + 1)];
        fixed (byte* p = bytes)
            if (Native.node_label(project, id, p, (nuint)bytes.Length) != length)
                throw new InvalidDataException("Node label changed");
        return Utf8.GetString(bytes, 0, length);
    }

    // Undo detaches an item from its folder but leaves the node alive for redo.
    public sealed record BinEntry(ulong Id, ulong? Parent, string? Folder);

    public IReadOnlyList<BinEntry> BinEntries()
    {
        CheckAccess();
        return WalkBin().ToList();
    }

    private IEnumerable<ulong> BinItems() => WalkBin().Select(item => item.Id);

    private IEnumerable<BinEntry> WalkBin()
    {
        ulong root = Native.project_root(project);
        var visited = new HashSet<ulong>();
        var stack = new Stack<(ulong, ulong?)>();
        stack.Push((root, null));
        while (stack.TryPop(out var next))
        {
            var (id, parent) = next;
            if (Native.node_id_is_valid(id) == 0) throw new InvalidDataException("Invalid project item");
            if (!visited.Add(id)) continue;
            if (id != root)
                yield return new(id, parent, Native.node_kind(project, id) == 1 ? NodeLabel(id) : null);
            for (int i = Native.folder_child_count(project, id) - 1; i >= 0; i--)
                stack.Push((Native.folder_child_at(project, id, i), id == root ? null : id));
        }
    }

    public static void SetPathMappings(string json)
    {
        var bytes = Utf8.GetBytes(json);
        fixed (byte* p = bytes)
            if (Native.editor_set_path_mappings(p, (nuint)bytes.Length) == 0)
                throw new ArgumentException("Invalid path mappings", nameof(json));
    }

    public void RelocatePathPrefix(string source, string target)
    {
        CheckAccess();
        var from = Utf8.GetBytes(source);
        var to = Utf8.GetBytes(target);
        fixed (byte* s = from, t = to)
            if (Native.editor_relocate_path_prefix(session, s, (nuint)from.Length, t, (nuint)to.Length) == 0)
                throw new IOException("No media paths matched the selected prefix");
    }

    public IReadOnlyList<string> FootagePaths()
    {
        CheckAccess();
        var paths = new List<string>();
        foreach (ulong id in BinItems())
        {
            if (Native.footage_filename(project, id, null, 0) > 0) paths.Add(FootagePath(id));
        }
        return paths;
    }

    // Legacy projects may contain sequences not mounted under the root folder.
    public IReadOnlyList<Sequence> VideoSequences()
    {
        CheckAccess();
        var result = new List<Sequence>();
        int count = Native.project_node_count(project);
        if (count < 0) throw new InvalidDataException("Invalid node count");
        for (int index = 0; index < count; ++index)
        {
            ulong id = Native.project_node_at(project, index);
            int w, h;
            if (Native.sequence_geometry(project, id, &w, &h) == 0) continue;
            result.Add(new(id, NodeLabel(id), w, h, Native.sequence_frame_rate(project, id), IsInterlaced(id)));
        }
        return result;
    }
}
