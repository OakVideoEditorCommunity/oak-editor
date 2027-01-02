using Microsoft.Win32.SafeHandles;
using System.Text;

namespace Quercus;

internal sealed class SessionHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Own the native editing session through a safe handle.</summary>
    internal SessionHandle(nint address) : base(true) => SetHandle(address);
    /// <summary>Release the session through its matching native destructor.</summary>
    protected override bool ReleaseHandle()
    {
        Native.editor_release(handle);
        return true;
    }
}

internal sealed class ProjectHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Retain a project independently of a managed session wrapper.</summary>
    internal ProjectHandle(nint address) : base(true) => SetHandle(address);
    /// <summary>Release the retained native project reference.</summary>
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

    /// <summary>Bind project access and session lifetime to the creating thread.</summary>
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

    /// <summary>Normalize the working space used by imported projects.</summary>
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

    /// <summary>Create an editor for a fresh project.</summary>
    public static EditorSession Create() => new(Native.editor_new(), 0);

    /// <summary>Open the supplied project under an editor session.</summary>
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

    /// <summary>Require the thread that created the session.</summary>
    private void CheckThread()
    {
        if (owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Access from another thread");
    }

    /// <summary>Reject cross-thread access and use after disposal.</summary>
    private void CheckAccess()
    {
        CheckThread();
        ObjectDisposedException.ThrowIf(session.IsClosed, this);
    }

    /// <summary>Close the session and its associated native resources on the owning thread.</summary>
    public void Dispose()
    {
        CheckThread();
        overlay?.Dispose();
        project.Dispose();
        session.Dispose();
    }

    /// <summary>Persist the current native project to the requested path.</summary>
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

    /// <summary>Create a sequence using the engine defaults.</summary>
    public ulong CreateSequence(string name) =>
        RunEdit(EditOperation.CreateSequence, default, name).primary;

    /// <summary>Set the destination for commands that act on the active sequence.</summary>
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

    /// <summary>Apply video format settings to the selected sequence.</summary>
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

    /// <summary>Read the field mode for the requested sequence.</summary>
    private bool IsInterlaced(ulong id) => Native.sequence_interlaced(project, id) switch
    {
        0 => false,
        1 => true,
        _ => throw new InvalidDataException("Missing scan mode")
    };

    /// <summary>Decode a node’s display label from native text.</summary>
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
    public sealed record BinEntry(ulong Id, ulong? Parent, string? Folder)
    {
        public string Label { get; init; } = "";
    }

    /// <summary>Rename a mounted project node through the undoable graph label command.</summary>
    public void RenameBinEntry(ulong id, string name)
    {
        CheckAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        if (name.Any(char.IsControl) || !BinItems().Contains(id)) throw new ArgumentException(nameof(name));
        if (NodeLabel(id) == name) return;
        RunEdit(EditOperation.RenameBlocks, new() { ids = (nint)(&id), ids_len = 1 }, name);
    }

    /// <summary>List project entries with their bin membership.</summary>
    public IReadOnlyList<BinEntry> BinEntries()
    {
        CheckAccess();
        return WalkBin(true).ToList();
    }

    /// <summary>Enumerate item IDs independently of display names.</summary>
    private IEnumerable<ulong> BinItems() => WalkBin().Select(item => item.Id);

    /// <summary>Traverse nested folders while retaining the enclosing bin.</summary>
    private IEnumerable<BinEntry> WalkBin(bool labels = false)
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
            {
                bool folder = Native.node_kind(project, id) == 1;
                var label = labels || folder ? NodeLabel(id) : "";
                yield return new(id, parent, folder ? label : null) { Label = label };
            }
            for (int i = Native.folder_child_count(project, id) - 1; i >= 0; i--)
                stack.Push((Native.folder_child_at(project, id, i), id == root ? null : id));
        }
    }

    /// <summary>Supply workstation-specific path mappings to the native project.</summary>
    public static void SetPathMappings(string json)
    {
        var bytes = Utf8.GetBytes(json);
        fixed (byte* p = bytes)
            if (Native.editor_set_path_mappings(p, (nuint)bytes.Length) == 0)
                throw new ArgumentException("Invalid path mappings", nameof(json));
    }

    /// <summary>Rewrite a common source root while preserving relative media names.</summary>
    public void RelocatePathPrefix(string source, string target)
    {
        CheckAccess();
        var from = Utf8.GetBytes(source);
        var to = Utf8.GetBytes(target);
        fixed (byte* s = from, t = to)
            if (Native.editor_relocate_path_prefix(session, s, (nuint)from.Length, t, (nuint)to.Length) == 0)
                throw new IOException("No media paths matched the selected prefix");
    }

    /// <summary>Collect source paths for relocation or missing-media checks.</summary>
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
    /// <summary>Enumerate video sequences and their format metadata.</summary>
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
