using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private bool HasWriterLease => writerSession != Guid.Empty;
    private LibraryRevision liveRevision;
    private Task<bool>? pendingCommit;
    private Guid writerSession;
    private long nextHeartbeat;
    private Task? renewing;

    /// <summary>Send a lease operation for a particular revision and writer session.</summary>
    private Task<string> LeaseRequest(LibraryTarget target, LibraryRevision revision, Guid session, string action) =>
        ApplyRow(target, action, revision.Uuid, null, Environment.UserName, null, revision, session);

    /// <summary>Schedule writer renewal while the library is active.</summary>
    private void Heartbeat()
    {
        if (Environment.TickCount64 < nextHeartbeat || renewing is { IsCompleted: false }) return;
        nextHeartbeat = Environment.TickCount64 + 20_000;
        renewing = RenewWriter(targetLibrary!, liveRevision, writerSession);
    }

    /// <summary>Extend the current writer lease without adopting stale replies.</summary>
    private async Task RenewWriter(LibraryTarget target, LibraryRevision revision, Guid session)
    {
        try { await LeaseRequest(target, revision, session, "renew"); }
        catch (Exception error)
        {
            if (pendingCommit is { IsCompleted: false } commit) await commit;
            if (writerSession != session || windowClosed) return;
            DetachLibrary();
            LeaseBanner.IsVisible = true;
            Title = Labels.WindowTitle + Labels.Translate("ui.LibraryAutosave.autosave_stopped_save_a_copy", " · Autosave stopped, save a copy");
            status.Text = Labels.Translate("manager.lease.lost",
                Local("写锁已失效，请另存副本。", "Writer lease lost. Save a copy.")) + " " + error.Message;
        }
    }

    // A process exiting during release is safe because the lease expires.
    // Never let a delayed release from an old window unlock a newer session.
    /// <summary>Relinquish write access for the closing session.</summary>
    private async Task ReleaseWriter(LibraryTarget target, LibraryRevision revision, Guid session)
    {
        try { await LeaseRequest(target, revision, session, "release"); }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
    }

    // Live opens retain the selected row identity and take a backup before
    // enabling autosave. The context action remains an independent copy.
    /// <summary>Open a managed working copy for live edits.</summary>
    private async Task OpenLive(LibrarySnapshot snapshot, LibraryTarget target, int index)
    {
        if (picking || document != null || snapshot != library || target != targetLibrary) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        contention.Content = null;
        using var cancel = new CancellationTokenSource();
        copying = cancel;
        status.Text = Labels.Opening;
        try
        {
            var entry = snapshot.Projects[index];
            // Another writer may have saved since the manager opened. Take
            // the revision and bytes from the same fresh snapshot, while
            // retaining the row identity originally selected by the user.
            var original = snapshot.Revision(index);
            var progress = new Progress<int>(pages =>
            {
                if (copying == cancel && !cancel.IsCancellationRequested && pages > 0)
                    status.Text = $"{Labels.Opening}   {entry.Name}   " + Local($"剩余 {pages} 页", $"{pages} pages left");
            });
            using var latest = await LibrarySnapshot.CreateAsync(target.Path, cancel.Token, progress);
            status.Text = $"{Labels.Opening}   {entry.Name}";
            int row = latest.Projects.ToList().FindIndex(item => item.Uuid == entry.Uuid);
            var token = row < 0 ? default : latest.Revision(row);
            if (token.Row != original.Row)
                throw new IOException(Labels.Translate("ui.LibraryAutosave.project_replaced_reopen_the_library", "Project replaced. Reopen the library."));
            entry = latest.Projects[row];
            target.Verify();
            var session = Guid.NewGuid();
            await LeaseRequest(target, token, session, "acquire");
            string backup;
            try
            {
                cancel.Token.ThrowIfCancellationRequested();
                var prepared = await LibraryLease.PrepareAsync(async () =>
                {
                    string file = await target.BackupAsync(Path.Combine(WorkspaceState, "library-backups"), cancel.Token);
                    return (file, data: await Task.Run(() => latest.ReadProject(row, cancel.Token)));
                }, () => LeaseRequest(target, token, session, "renew"), TimeSpan.FromSeconds(20));
                backup = prepared.file;
                var data = prepared.data;
                target.Verify();
                await LeaseRequest(target, token, session, "renew");
                cancel.Token.ThrowIfCancellationRequested();
                Begin(EditorSession.RestoreOve(data), entry.Name);
            }
            catch
            {
                await ReleaseWriter(target, token, session);
                throw;
            }
            StartWriter(entry, token, session);
            status.Text += $" · {backup}";
        }
        catch (Exception) when (cancel.IsCancellationRequested && document == null) { status.Text = Labels.Cancelled; }
        catch (LibraryBusy error)
        {
            status.Text = error.Message;
            contention.Content = WriterChoices(
                () => { if (library == snapshot) opening = OpenLive(snapshot, target, index); },
                () => { if (library == snapshot) opening = OpenEntry(snapshot, index); });
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { copying = null; picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    /// <summary>Present alternatives when another writer holds the lease.</summary>
    private Avalonia.Controls.StackPanel WriterChoices(Action retry, Action copy) => Row(
        ActionButton(Labels.Translate("manager.lease.retry", Local("重试", "Retry")), retry),
        ActionButton(Labels.Translate("manager.lease.copy", Local("打开独立副本", "Open independent copy")), copy));

    /// <summary>Initialize editing and renewal for a writable session.</summary>
    private void StartWriter(LibraryEntry entry, LibraryRevision token, Guid session)
    {
        writerSession = session;
        queuedRevision = -1;
        pendingCommit = null;
        document.Edited += QueueEdit;
        nextHeartbeat = Environment.TickCount64 + 20_000;
        liveRevision = token;
        ResumeLastChat();
        historyRows.Clear();
        previousNativeSteps = NativeSteps;
        historyCursor = historyLimit = token.Sequence;
        undoItem.IsEnabled = undo.IsEnabled = CanUndo;
        redoItem.IsEnabled = redo.IsEnabled = CanRedo;
        Title = $"{entry.Name} — {Labels.WindowTitle}";
        status.Text = string.Empty;
    }

    /// <summary>Disconnect library state from the active document.</summary>
    private void DetachLibrary()
    {
        if (writerSession != Guid.Empty)
        {
            document.Edited -= QueueEdit;
            var session = writerSession;
            writerSession = Guid.Empty;
            var revision = liveRevision;
            var target = targetLibrary!;
            // Closing is synchronous in the desktop lifetime. Keep the pinned
            // target alive until the bounded helper has finished its release.
            Task.Run(() => ReleaseWriter(target, revision, session)).GetAwaiter().GetResult();
        }
        if (!windowClosed) Title = Labels.WindowTitle;
    }

    // Capture on the document thread, before the next command can change
    // the graph. Only the head of the queue talks to the database. Every
    // successor uses its predecessor's acknowledged revision and lease.
    private long queuedRevision = -1;
    /// <summary>Queue a revision for ordered persistence.</summary>
    private void QueueEdit()
    {
        if (!HasWriterLease || queuedRevision == document.Revision) return;
        queuedRevision = document.Revision;
        long? branch = null;
        if (!navigatingHistory)
        {
            // Some SDK operations (e.g. creating a sequence) do not push a
            // native command. Crossing one must restore the database version
            // before it, not execute a stale command from an earlier graph.
            if (NativeSteps != previousNativeSteps + 1)
            {
                historyCursor += previousNativeSteps + 1;
                EditHistory.Clear();
            }
            branch = historyCursor + NativeSteps;
            historyLimit = branch.Value;
        }
        previousNativeSteps = NativeSteps;
        try
        {
            var bytes = document.LibraryCheckpoint();
            pendingCommit = CommitLive(pendingCommit, writerSession, queuedRevision, bytes, null, branch);
        }
        catch (Exception error)
        {
            // Detach only after any older in-flight write has concluded.
            pendingCommit = CommitLive(pendingCommit, writerSession, queuedRevision, null, error);
        }
    }

    /// <summary>Capture the current revision for a live save.</summary>
    private Task<bool> SaveLive(bool automatic = false)
    {
        if (!HasWriterLease) return Task.FromResult(false);
        document.ObserveProxy();
        if (document.Dirty && (!automatic || queuedRevision != document.Revision)) QueueEdit();
        return pendingCommit ?? Task.FromResult(!document.Dirty);
    }

    /// <summary>Wait for the preceding save and apply results only to the originating session.</summary>
    private async Task<bool> CommitLive(Task<bool>? previous, Guid session, long revision,
        byte[]? snapshot, Exception? captureError, long? branch = null)
    {
        // Publish the tail task before any callback can enqueue a later edit.
        await Task.Yield();
        if (previous != null && !await previous) return false;
        if (writerSession != session) return false;
        try
        {
            if (captureError != null) throw captureError;
            var target = targetLibrary!;
            var next = await ApplyRow(target, "commit", liveRevision.Uuid, snapshot, null, null, liveRevision);
            target.Verify();
            liveRevision = liveRevision with { Sequence = long.Parse(next, System.Globalization.CultureInfo.InvariantCulture) };
            if (branch is long index) historyRows[index] = liveRevision.Sequence;
            document.AcknowledgeLibrarySave(revision);
            status.Text = $"{Labels.Saved} · {target.Path} · {liveRevision.Sequence}";
            return true;
        }
        catch (Exception error)
        {
            // An IPC failure may have occurred after commit. Keep local edits
            // and never switch to a fresh revision behind the user's back.
            DetachLibrary();
            LeaseBanner.IsVisible = true;
            Title = Labels.WindowTitle + Labels.Translate("ui.LibraryAutosave.autosave_stopped_save_a_copy", " · Autosave stopped, save a copy");
            status.Text = Labels.Translate("ui.LibraryAutosave.library_autosave_stopped_save_a_copy", "Library autosave stopped. Save a copy. ") + error.Message;
            return false;
        }
    }

    /// <summary>Drain outstanding edits before leaving the project.</summary>
    private async Task<bool> FinishLibraryEdits()
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (EditorSession.OpenFxEnabled)
            {
                transport.Stop();
                await DrainPreview();
            }
            return await SaveLive();
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; return false; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    /// <summary>Complete shutdown after pending library writes settle.</summary>
    private async void CloseAfterLibrarySave()
    {
        // A synchronously rejected save must not re-enter Window.Closing.
        if (await FinishLibraryEdits() && !windowClosed)
            Avalonia.Threading.Dispatcher.UIThread.Post(Close);
    }
}
