namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Serialize the live session, including markers and work area.
    /// Does not mark the document clean or change the current save target.</summary>
    public byte[] CaptureOve()
    {
        CheckAccess();
        lock (renderLock) return CaptureExclusive();
    }

    /// <summary>Defer automatic recovery snapshots while another thread renders.</summary>
    public byte[]? TryCaptureOve()
    {
        CheckAccess();
        if (!Monitor.TryEnter(renderLock)) return null;
        try { return CaptureExclusive(); }
        finally { Monitor.Exit(renderLock); }
    }

    /// <summary>Size and copy the serialized project while holding exclusive session access.</summary>
    private byte[] CaptureExclusive()
    {
        int size = Native.editor_save_to_bytes(session, null, 0);
        if (size <= 0 || size >= Array.MaxLength) throw new IOException($"Snapshot failed ({size})");
        byte[] xml = new byte[size + 1];
        fixed (byte* p = xml)
        {
            int written = Native.editor_save_to_bytes(session, p, (nuint)xml.Length);
            if (written != size || xml[size] != 0)
                throw new IOException($"Snapshot size changed ({size}, {written})");
        }
        Array.Resize(ref xml, size);
        return xml;
    }

    /// <summary>Recover as an independent, untitled session.</summary>
    public static EditorSession RestoreOve(ReadOnlySpan<byte> xml)
    {
        if (xml.IsEmpty) throw new InvalidDataException("Empty snapshot");
        int version = 0, error = 0;
        fixed (byte* p = xml)
        {
            nint project = Native.project_load_from_bytes(p, (nuint)xml.Length, &version, &error);
            if (project == 0) throw new InvalidDataException($"Cannot load snapshot ({version}, {error})");
            // This call adopts the reference, unlike editor_project.
            return new(Native.editor_from_project_handle(project), version);
        }
    }

    public bool IsModified
    {
        get { CheckAccess(); return Native.project_modified(project) != 0; }
    }

    public string Filename
    {
        get
        {
            CheckAccess();
            int length = Native.project_filename(project, null, 0);
            if (length < 0) throw new InvalidDataException("Project filename unavailable");
            var bytes = new byte[checked(length + 1)];
            fixed (byte* p = bytes)
                if (Native.project_filename(project, p, (nuint)bytes.Length) != length)
                    throw new InvalidDataException("Filename changed");
            return Utf8.GetString(bytes, 0, length);
        }
    }

    /// <summary>Insert a named marker at a nonnegative rational position.</summary>
    public void AddMarker(Rational time, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(time.Numerator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(time.Denominator);
        RunEdit(EditOperation.MarkerAdd, new() { rate = time }, name);
    }

    /// <summary>Copy marker labels out of native storage for the current session.</summary>
    public IReadOnlyList<string> MarkerNames()
    {
        CheckAccess();
        int count = Native.editor_marker_count(session);
        if (count < 0) throw new InvalidDataException("Cannot read markers");
        var names = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            int length = Native.editor_marker_name_at(session, i, null, 0);
            if (length < 0) throw new InvalidDataException("Missing marker");
            byte[] bytes = new byte[checked(length + 1)];
            fixed (byte* p = bytes)
                if (Native.editor_marker_name_at(session, i, p, (nuint)bytes.Length) != length)
                    throw new InvalidDataException("Marker changed");
            names.Add(Utf8.GetString(bytes, 0, length));
        }
        return names;
    }
}
