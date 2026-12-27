namespace Quercus;

public sealed unsafe partial class EditorSession
{
    // Adopt on the caller's editor thread, never on the I/O worker.
    public sealed class ImportResult : IDisposable
    {
        private ProjectHandle? project;
        /// <summary>Own the imported native project until a session accepts it.</summary>
        internal ImportResult(ProjectHandle project) => this.project = project;

        /// <summary>Consume the imported project once when opening an editor session.</summary>
        public EditorSession Open()
        {
            using var handle = Interlocked.Exchange(ref project, null)
                ?? throw new ObjectDisposedException(nameof(ImportResult));
            nint address = Native.editor_from_project_handle(handle.DangerousGetHandle());
            handle.SetHandleAsInvalid();
            return new(address, 0);
        }

        /// <summary>Release a result abandoned before opening.</summary>
        public void Dispose() => Interlocked.Exchange(ref project, null)?.Dispose();
    }

    /// <summary>Resolve an absolute path and check its supported interchange suffix.</summary>
    private static string InterchangePath(string path)
    {
        string full = Path.GetFullPath(path);
        if (Path.GetExtension(full).ToLowerInvariant() is not (".otio" or ".fcpxml"))
            throw new ArgumentException("Expected .otio or .fcpxml");
        return full;
    }

    /// <summary>Import a timeline away from the UI and return a single-use project result.</summary>
    public static Task<ImportResult> ImportTimelineAsync(string source, CancellationToken cancel = default)
    {
        if (Path.GetExtension(source).Equals(".ove", StringComparison.OrdinalIgnoreCase))
        {
            string file = Path.GetFullPath(source);
            return Task.Run(() =>
            {
                using var input = Open(file);
                cancel.ThrowIfCancellationRequested();
                return new ImportResult(new ProjectHandle(Native.editor_project(input.session)));
            }, cancel);
        }
        string path = InterchangePath(source);
        return Task.Run(() =>
        {
            var project = new ProjectHandle(Exchange(path, null, cancel));
            if (project.IsInvalid) throw new InvalidDataException("Missing imported project");
            using var result = new ImportResult(project);
            using var probe = result.Open();
            probe.RunEdit(EditOperation.ReprobeUnprobedFootage, default, "");
            cancel.ThrowIfCancellationRequested();
            return new ImportResult(new ProjectHandle(Native.editor_project(probe.session)));
        }, cancel);
    }

    // Consume only a detached loader result. The live project keeps its identity and history.
    public ulong ImportSequences(ImportResult source, string name, ulong? parent = null)
    {
        CheckAccess();
        using var input = source.Open();
        var bytes = Utf8.GetBytes(name);
        fixed (byte* p = bytes)
        {
            ulong folder = Native.editor_import_sequences(session, input.session,
                parent ?? Native.project_root(project), p, (nuint)bytes.Length);
            if (folder == uint.MaxValue) throw new InvalidDataException("Cannot import sequences into this folder.");
            return folder;
        }
    }

    // The engine follows the clip texture chain, including effects before the sequence.
    public ulong? NestedSequence(ulong clip)
    {
        CheckAccess();
        ulong id = Native.editor_multicam_connected_sequence(session, clip);
        return Native.node_id_is_valid(id) != 0 ? id : null;
    }

    /// <summary>Export an isolated timeline snapshot under the destination replacement policy.</summary>
    public Task ExportTimelineAsync(string destination, CancellationToken cancel = default, ExportReplacement? replacement = null)
    {
        CheckAccess();
        cancel.ThrowIfCancellationRequested();
        string path = InterchangePath(destination);
        ExportReplacement.Validate(path, replacement);
        if (VideoSequences().Count == 0) throw new InvalidOperationException("No sequences");
        var snapshot = new ProjectHandle(Native.project_deep_copy(project));
        if (snapshot.IsInvalid) throw new InvalidOperationException("Cannot snapshot project");
        return Task.Run(() =>
        {
            using (snapshot)
                WriteExport(path, file => Exchange(file, snapshot, cancel), cancel, replacement);
        });
    }

    /// <summary>Run native interchange with a project snapshot for export or no project for
    /// import.</summary>
    private static nint Exchange(string path, ProjectHandle? snapshot, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var bytes = Utf8.GetBytes(path);
        ulong task;
        fixed (byte* p = bytes)
            task = snapshot == null ? Native.task_project_load_otio(p, (nuint)bytes.Length)
                : Native.task_project_save_otio(snapshot, p, (nuint)bytes.Length);
        if (task == 0) throw new IOException("Cannot start timeline exchange");
        try
        {
            using var registration = cancel.Register(() => Native.task_cancel(task));
            bool ok = Native.task_wait(task) != 0;
            cancel.ThrowIfCancellationRequested();
            if (!ok) throw new IOException(GraphText((p, n) => Native.task_error(task, p, n)));
            return snapshot == null ? Native.task_take_project(task) : 0;
        }
        finally { Native.task_release(task); }
    }
}
