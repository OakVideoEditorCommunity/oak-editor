using Avalonia.Controls;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private const int CopyReadFailed = 5, CopyWriteFailed = 6;
    private LibraryTarget? targetLibrary;
    private sealed class LibraryBusy(string message) : IOException(message);
    private sealed class LibraryExitException(int exitCode) : Exception
    {
        public int ExitCode { get; } = exitCode;
    }
    private Avalonia.Controls.ContentControl contention = new();

    // The engine caches live SQLite connections by URI. A short-lived helper
    // keeps those connections away from snapshots and the global undo stack.
    /// <summary>Execute a library command in the worker process.</summary>
    internal static int LibraryWorker()
    {
        try
        {
            using var input = new BinaryReader(Console.OpenStandardInput());
            string path = input.ReadString(), action = input.ReadString(), value = input.ReadString();
            EditorSession.ConfigureSnapshotInterval(input.ReadInt32());
            var expected = (input.ReadUInt64(), input.ReadUInt64());
            // Deserialization and OVE staging can take seconds. Check the
            // original volume/file pair after both, at the native boundary.
            bool remote = path.StartsWith("quercusdb+pg://", StringComparison.Ordinal);
            // Check the expected local file identity before a mutation.
            void Verify()
            {
                if (!remote) LibraryTarget.VerifyExpected(path, expected);
            }
            if (action == "history")
            {
                Verify();
                ReadHistory(path, value, input.ReadString());
                Verify();
                return 0;
            }
            if (remote && action is "list" or "read" or "head" or "details" or "export")
            {
                WriteRemoteResult(path, action, value, input.ReadString());
                return 0;
            }
            if (action is "commit" or "rename-live" or "acquire" or "renew" or "release")
            {
                var revision = new LibraryRevision(value, input.ReadInt64(), input.ReadInt64());
                var session = new Guid(input.ReadBytes(16));
                if (action == "rename-live")
                {
                    EditorSession.RenameLeased(path, revision, session, input.ReadString(), input.ReadString(), Verify);
                    Console.Write("0");
                    return 0;
                }
                if (action != "commit")
                {
                    Verify();
                    var op = action switch { "acquire" => WriterOperation.Acquire, "renew" => WriterOperation.Renew,
                        _ => WriterOperation.Release };
                    var busy = EditorSession.WriterLease(path, revision, session, input.ReadString(), op);
                    // ASCII framing also works with non-UTF-8 Windows consoles.
                    Console.Write(busy is { } held ? held.SecondsLeft.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + "/" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(held.Owner)) : "0");
                    return 0;
                }
                int count = input.ReadInt32();
                var data = input.ReadBytes(count);
                if (data.Length != count) throw new EndOfStreamException();
                using var project = EditorSession.RestoreOve(data);
                Verify();
                Console.Write(project.CommitLeased(path, revision, Verify, session).ToString(System.Globalization.CultureInfo.InvariantCulture));
                return 0;
            }
            string id = action switch
            {
                "rename" => EditorSession.RenameLibraryEntry(path, new(value, input.ReadString()), input.ReadString(), Verify),
                "delete" => DeleteVersion(path, value, input, remote, Verify),
                "new" => EditorSession.CreateLibraryEntry(path, value, Verify),
                "duplicate" when remote => DuplicateRemote(path, value),
                "duplicate" => EditorSession.DuplicateLibraryEntry(path, value, Verify),
                "import" => EditorSession.ImportLibraryEntry(path, value, Verify),
                "copy" => EditorSession.CopyToLibrary(path, input.ReadBytes(input.ReadInt32()), value, Verify),
                _ => throw new InvalidDataException()
            };
            Console.Write(id);
            return 0;
        }
        catch (LibraryExitException exit) { return exit.ExitCode; }
        // The worker never migrates. Hand the read-only schema validation
        // failure back through a dedicated exit code instead of stderr text.
        catch (LibraryOperationException schema) when (LibrarySchemaFeedback.IsSchemaFailure(schema))
        { return LibrarySchemaFeedback.SchemaExitCode; }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }

    /// <summary>Copy the committed remote snapshot through the same OVE path as Save a Copy.</summary>
    private static string DuplicateRemote(string path, string uuid)
    {
        // A library rename can leave the embedded title behind. Resolve the row
        // name separately and never rename or acquire a writer on the original.
        string name;
        byte[] snapshot;
        try
        {
            var revision = EditorSession.ReadLibraryRevision(path, uuid);
            name = EditorSession.ListLibraryRows(path).Single(row => row.Entry.Uuid == uuid).Entry.Name;
            using var project = EditorSession.OpenLibraryProject(path, uuid);
            snapshot = project.CaptureOve();
            if (EditorSession.ReadLibraryRevision(path, uuid) != revision)
                throw new LibraryExitException(CopyReadFailed);
        }
        catch (LibraryOperationException e) when (LibrarySchemaFeedback.IsSchemaFailure(e)) { throw; }
        catch (Exception) { throw new LibraryExitException(CopyReadFailed); }

        // Import assigns a fresh UUID. Do not retry if the worker loses contact
        // after submission, since the server may already have committed the row.
        try { return EditorSession.CopyToLibrary(path, snapshot, name + " (copy)"); }
        catch (Exception) { throw new LibraryExitException(CopyWriteFailed); }
    }

    /// <summary>Delete a specific version subject to the expected library state.</summary>
    private static string DeleteVersion(string path, string uuid, BinaryReader input, bool remote, Action verify)
    {
        string expected = input.ReadString();
        var confirmed = new LibraryRevision(uuid, input.ReadInt64(), input.ReadInt64());
        if (remote) BackupRemote(path, confirmed, input.ReadString());
        verify();
        try
        {
            return EditorSession.DeleteLibraryVersion(path, confirmed, expected);
        }
        catch (LibraryOperationException error)
        {
            var failure = LibraryDeleteFeedback.ClassifyFailure(error.Code,
                () => EditorSession.ProbeWriterLease(path, confirmed.Uuid));
            if (failure != LibraryDeleteFailure.Failed)
                throw new LibraryExitException(LibraryDeleteFeedback.ExitCode(failure));
            throw;
        }
    }

    /// <summary>Dispatch a row operation against the selected library target.</summary>
    private async Task<string> ApplyRow(LibraryTarget target, string action, string value, byte[]? snapshot, string? name, string? expected, LibraryRevision? revision = null, Guid? session = null, LibraryRevision? confirmed = null, CancellationToken cancelRead = default)
    {
        cancelRead.ThrowIfCancellationRequested();
        target.Verify();
        var start = EditorProcess();
        start.ArgumentList.Add("--library-add");
        bool usesPlugins = EditorSession.OpenFxEnabled && action is "commit" or "copy" or "duplicate" or "import" or "read" or "details" or "export";
        if (usesPlugins)
            start.ArgumentList.Add("--ofx");
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException(Labels.NoData);
        var result = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        bool reading = action is "history" or "list" or "read" or "head" or "details" or "export";
        bool managing = action is "acquire" or "renew" or "release";
        using var deadline = new CancellationTokenSource(managing ? TimeSpan.FromSeconds(8) : TimeSpan.FromMinutes(2));
        using var registration = reading ? cancelRead.Register(deadline.Cancel) : default;
        // Cancellation of a blocked OS pipe write is not guaranteed. A
        // separate callback must be able to release the writer on timeout.
        using var watchdog = deadline.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception e) { Console.Error.WriteLine(e.Message); }
        });
        string id;
        try
        {
            using (var stream = process.StandardInput.BaseStream)
            {
                using var header = new MemoryStream();
                using var writer = new BinaryWriter(header);
                target.WriteLocation(writer);
                writer.Write(action);
                writer.Write(value);
                writer.Write(preferences.SnapshotSeconds);
                var identity = target.Identity;
                writer.Write(identity.Volume);
                writer.Write(identity.File);
                if (reading) writer.Write(name ?? throw new InvalidDataException());
                if (action is "rename" or "delete") writer.Write(expected ?? throw new InvalidDataException());
                if (action == "delete")
                {
                    if (confirmed is not { } tokenToDelete || tokenToDelete.Uuid != value) throw new InvalidDataException();
                    writer.Write(tokenToDelete.Row);
                    writer.Write(tokenToDelete.Sequence);
                }
                if (action == "rename" || (target.Remote && action == "delete")) writer.Write(name ?? throw new InvalidDataException());
                if (revision is { } token)
                {
                    writer.Write(token.Row);
                    writer.Write(token.Sequence);
                    writer.Write((session ?? writerSession).ToByteArray());
                    if (action == "rename-live")
                    {
                        if (token.Uuid != value) throw new InvalidDataException();
                        writer.Write(expected ?? throw new InvalidDataException());
                        writer.Write(name ?? throw new InvalidDataException());
                    }
                    if (managing) writer.Write(name ?? "Oak");
                }
                if (snapshot != null) writer.Write(snapshot.Length);
                await stream.WriteAsync(header.ToArray(), deadline.Token);
                if (snapshot != null) await stream.WriteAsync(snapshot, deadline.Token);
            }
            await process.WaitForExitAsync(deadline.Token);
            id = (await result.WaitAsync(deadline.Token)).Trim();
            await error.WaitAsync(deadline.Token);
        }
        catch (Exception failure)
        {
            // Cancellation cannot prove whether COMMIT already ran. Stop the
            // helper before dropping the lease and never retry this snapshot.
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            if (reading) cancelRead.ThrowIfCancellationRequested();
            throw new IOException(Labels.Translate("ui.LibraryCommands.write_outcome_unknown_reopen_the_library", "Write outcome unknown. Reopen the library."), failure);
        }
        if (reading) cancelRead.ThrowIfCancellationRequested();
        if (action == "delete" && LibraryDeleteFeedback.MessageForExitCode(process.ExitCode, Local) is { } deleteFeedback)
            throw new IOException(deleteFeedback);
        if (process.ExitCode == LibrarySchemaFeedback.SchemaExitCode)
            throw new IOException(Labels.Translate("ui.LibraryCommands.remote_library_schema_incompatible",
                Local("远程项目库尚未初始化或表结构不兼容，请联系管理员初始化或升级。",
                    "The remote project library is not initialized or its schema is incompatible. Contact your administrator to initialize or upgrade it.")));
        if (target.Remote && action == "duplicate" && process.ExitCode == CopyReadFailed)
            throw new IOException(Labels.Translate("manager.copy.read_failed",
                "Could not read a stable project snapshot. Refresh the library and check that the project opens."));
        if (target.Remote && action == "duplicate" && process.ExitCode == CopyWriteFailed)
            throw new IOException(Labels.Translate("manager.copy.write_failed",
                "Could not confirm the copy was saved. Refresh the library before retrying."));
        if (usesPlugins && (process.ExitCode is < 0 or >= 128))
            throw new IOException(Labels.Translate("manager.plugin_worker_crash",
                "The OpenFX library helper stopped unexpectedly. Check plug-ins and refresh the library before retrying.") +
                $" ({action}, {process.ExitCode})");
        if (target.Remote && process.ExitCode != 0)
            throw new IOException(Labels.Translate("ui.LibraryCommands.postgresql_operation_failed_check_the_connection", "PostgreSQL operation failed. Check the connection, permissions and project version."));
        if (reading && process.ExitCode == 0 && id == "0") return id;
        if (managing && process.ExitCode == 0 && id.Split('/', 2) is [var left, var encoded] && long.TryParse(left, out var seconds))
        {
            string holder = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            throw new LibraryBusy(Labels.Translate("manager.lease.busy", Local(
                "项目当前由 {owner} 占用，当前租期剩余 {seconds} 秒。",
                "This project is locked by {owner}. Current lease remaining {seconds}s."))
                .Replace("{seconds}", seconds.ToString()).Replace("{owner}", holder));
        }
        if (process.ExitCode != 0 || (managing && id != "0") || (revision.HasValue
            ? !long.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)
            : !Guid.TryParse(id, out _)))
            throw new IOException(Labels.Translate("ui.LibraryCommands.refresh_the_library_to_check_the", "Refresh the library to check the write result. ") +
                (target.Remote ? "" : await error));
        return id;
    }

    /// <summary>Describe the active library in the manager.</summary>
    private Control LibraryHeader(string path)
    {
        contention = new();
        columnLabels = ManagerColumns();
        return new StackPanel { Spacing = 6, Children = { contention, columnLabels } };
    }

    /// <summary>Begin project creation with the selected library.</summary>
    private async Task NewProject()
    {
        if (picking || document != null || windowClosed) return;
        if (targetLibrary == null) await RestoreNewProjectLibrary();
        if (targetLibrary is not { } target) return;
        var setup = await ShowNewProjectDialog(target);
        if (setup == null || windowClosed || targetLibrary != target || document != null) return;
        string path = target.Path;
        string title = setup.Name;
        string? id = await WriteLibrary(path, "new", title);
        if (id == null || document != null || targetLibrary is not { } selected || selected.Path != path) return;
        target = selected;
        if (target.Remote)
            await OpenRemote(target, new(id, title), true);
        else if (library is { } snapshot)
        {
            int index = snapshot.Projects.ToList().FindIndex(project => project.Uuid == id);
            if (index >= 0) await OpenLive(snapshot, target, index);
        }
        await ApplyNewProjectSetup(id, setup);
    }

    /// <summary>Bring an existing project into the library.</summary>
    private async Task ImportLibrary(string path)
    {
        if (picking || document != null) return;
        try
        {
            picking = true;
            string? file;
            try { file = await chooseFile(Operation.LibraryImport); }
            finally { picking = false; }
            if (file != null) await WriteLibrary(path, "import", file);
        }
        catch (Exception error) { status.Text = error.Message; }
    }

    // The status should distinguish a committed write from a failed refresh.
    // Keep internal row identifiers and random backup names out of the UI.
    private string? lastLibraryBackup;
    private string LibraryBackupFolder => Path.Combine(WorkspaceState, "library-backups");

    /// <summary>Write the project to the chosen library target.</summary>
    private async Task<string?> WriteLibrary(string path, string action, string value, byte[]? snapshot = null, string? name = null, string? expected = null, LibraryRevision? confirmed = null)
    {
        if (picking || windowClosed || targetLibrary is not { } target || path != target.Path) return null;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        string? id = null;
        try
        {
            status.Text = Labels.Translate("ui.LibraryCommands.writing_to_library", "Writing to library");
            using var lease = !target.Remote && action is "delete" or "rename" ? LibraryLease.Acquire(WorkspaceState, target, value) : null;
            var backup = target.Remote ? "" : await target.BackupAsync(LibraryBackupFolder);
            if (target.Remote && action == "delete")
            {
                string folder = LibraryBackupFolder;
                Directory.CreateDirectory(folder);
                backup = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".ove");
                name = backup;
            }
            // Once a write starts its outcome may be unknown even on IPC
            // failure. Never leave an obsolete snapshot open for more edits.
            if (document == null) ReleaseLibrary();
            try { id = await ApplyRow(target, action, value, snapshot, name, expected, confirmed: confirmed); }
            finally
            {
                if (document == null)
                {
                    if (target.Remote) await RefreshRemote(target);
                    else await LoadLibrary(path);
                    if (!target.Remote && library == null)
                        throw new IOException(Labels.Translate("ui.LibraryCommands.refresh_cancelled_reopen_the_library", "Refresh cancelled. Reopen the library."));
                }
            }
            lastLibraryBackup = string.IsNullOrEmpty(backup) ? null : backup;
            status.Text = lastLibraryBackup == null ? Labels.Saved :
                Labels.Translate("ui.LibraryCommands.saved_backup_available_in_the_backups", "Saved · Backup available in the backups folder");
            return id;
        }
        catch (Exception error)
        {
            status.Text = id == null ? error.Message : $"{Labels.Saved} · {error.Message}";
            return null;
        }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    /// <summary>Save a separate copy without transferring ownership of the open document.</summary>
    private void CopyToLibrary()
    {
        if (targetLibrary?.Path is not string path || picking) return;
        AskValue(Labels.Translate("ui.LibraryCommands.save_as_new_library_project", "Save as new library project") + " — " + path, document.ProjectName, name =>
        {
            EnsureApplied();
            sequenceViewer.EndOverlay();
            var snapshot = document.LibraryCopy();
            opening = WriteLibrary(path, "copy", name, snapshot);
        });
    }
}
