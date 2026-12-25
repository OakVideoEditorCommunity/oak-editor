namespace Quercus;

public sealed unsafe partial class EditorSession
{
    // Adopt on the caller's editor thread, never on the I/O worker.
    public sealed class ImportResult : IDisposable
    {
        private ProjectHandle? project;
        internal ImportResult(ProjectHandle project) => this.project = project;

        public EditorSession Open()
        {
            using var handle = Interlocked.Exchange(ref project, null)
                ?? throw new ObjectDisposedException(nameof(ImportResult));
            nint address = Native.editor_from_project_handle(handle.DangerousGetHandle());
            handle.SetHandleAsInvalid();
            return new(address, 0);
        }

        public void Dispose() => Interlocked.Exchange(ref project, null)?.Dispose();
    }

    private static string InterchangePath(string path)
    {
        string full = Path.GetFullPath(path);
        if (Path.GetExtension(full).ToLowerInvariant() is not (".otio" or ".fcpxml"))
            throw new ArgumentException("Expected .otio or .fcpxml");
        return full;
    }

    public static Task<ImportResult> ImportTimelineAsync(string source, CancellationToken cancel = default)
    {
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
