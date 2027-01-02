using Quercus;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Oak.Application;

/// <summary>Per-document recovery files in the migration profile. Call from
/// the editor thread, between commands, including the initial capture.</summary>
public sealed class RecoveryJournal : IDisposable
{
    private readonly EditorSession editor;
    private readonly string directory;
    private readonly TimeProvider clock;
    private readonly TimeSpan interval;
    private readonly EditSubscription edits;
    private long checkpoint;
    private long undoPosition;
    private bool pending;
    private bool closed;
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Associate recovery snapshots with one session and use the supplied clock for checkpoint
    /// timing.</summary>
    public RecoveryJournal(EditorSession editor, string directory, TimeSpan interval, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        this.editor = editor;
        this.directory = Path.GetFullPath(directory);
        this.clock = clock ?? TimeProvider.System;
        this.interval = interval;
        checkpoint = this.clock.GetTimestamp();
        undoPosition = EditHistory.Position;
        edits = editor.Subscribe();
        pending = true;
    }

    /// <summary>Resolve a document ID relative to the absolute recovery directory.</summary>
    private static string Location(string directory, Guid id) =>
        Path.Combine(Path.GetFullPath(directory), $"oak-recovery-{id:N}.ove");

    /// <summary>Enumerate recoverable document IDs without treating unrelated files as snapshots.</summary>
    public static IEnumerable<Guid> Find(string directory)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(directory); }
        catch (FileNotFoundException) { yield break; }
        catch (DirectoryNotFoundException) { yield break; }
        if (!attributes.HasFlag(FileAttributes.Directory))
            throw new IOException("Recovery location is not a directory");
        foreach (string file in Directory.EnumerateFiles(directory, "oak-recovery-*.ove"))
        {
            string stem = Path.GetFileNameWithoutExtension(file);
            if (Guid.TryParseExact(stem["oak-recovery-".Length..], "N", out Guid id))
                yield return id;
        }
    }

    /// <summary>Restore a session from the recovery image identified by its document ID.</summary>
    public static EditorSession Recover(string directory, Guid id) =>
        EditorSession.RestoreOve(File.ReadAllBytes(Location(directory, id)));

    /// <summary>Return true only after a changed session has been checkpointed.</summary>
    public bool Tick()
        => Checkpoint(false) != null;

    /// <summary>Flag the in-memory document as newer than its last staged snapshot.</summary>
    internal void Invalidate() => pending = true;

    /// <summary>Force a pending checkpoint and report whether a snapshot was produced.</summary>
    public bool Flush() => Checkpoint(true) != null;

    /// <summary>Capture a consistent project image for recovery and return those same bytes to the
    /// writer.</summary>
    internal byte[]? Checkpoint(bool force)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        while (edits.TryRead(out _)) pending = true;
        long position = EditHistory.Position;
        if (position != undoPosition) pending = true;
        if (!pending || (!force && clock.GetElapsedTime(checkpoint) < interval)) return null;
        var snapshot = force ? editor.CaptureOve() : editor.TryCaptureOve();
        if (snapshot == null) return null;
        Directory.CreateDirectory(directory);
        WriteSnapshot(Location(directory, Id), snapshot, replace: true);
        undoPosition = position;
        pending = false;
        checkpoint = clock.GetTimestamp();
        return snapshot;
    }

    // A file opened from disk or the library never becomes a write target.
    internal void Attach(string path, byte[] opened)
    {
        var target = OveDestination(path);
        var pin = ProjectFileIdentity.Pin(target);
        savedFile?.Dispose();
        savedFile = pin;
        savedDigest = SHA256.HashData(opened);
        SavedPath = target;
    }

    public string? SavedPath { get; private set; }
    private byte[]? savedDigest;
    private SafeFileHandle? savedFile;
    public string? RetainedBackup { get; private set; }

    private string OveDestination(string path)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (!string.Equals(Path.GetExtension(path), ".ove", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected an .ove path", nameof(path));
        return Path.GetFullPath(path);
    }

    /// <summary>Replace an existing copy only when the user approved that version.</summary>
    public void SaveCopy(string path, ExportReplacement? replacement = null)
    {
        string target = OveDestination(path);
        byte[] snapshot = editor.CaptureOve();
        SaveFile(target, snapshot, update: false, replacement);
    }

    // An exchange snapshot must not change the active project or its dirty state.
    internal void ExportOve(string path, ExportReplacement? replacement)
    {
        string target = OveDestination(path);
        string temp = Stage(target, editor.CaptureOve());
        try { ExportReplacement.Publish(temp, target, replacement, CancellationToken.None); }
        catch { File.Delete(temp); throw; }
    }

    /// <summary>Save back to the known destination while checking for external changes.</summary>
    public void Save()
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (SavedPath is not { } target || savedDigest == null)
            throw new InvalidOperationException("Save a new copy first");
        SaveFile(target, editor.CaptureOve(), update: true);
    }

    // A preview can hold the render lock. A timer tick may skip that frame,
    // while an explicit save or shutdown always waits for a complete snapshot.
    internal bool TrySave()
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (SavedPath == null || savedDigest == null || editor.TryCaptureOve() is not {} bytes) return false;
        SaveFile(SavedPath, bytes, update:true);
        return true;
    }

    /// <summary>Stage bytes beside the destination so the final move stays on one filesystem.</summary>
    private static string Stage(string target, byte[] data)
    {
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $".oak-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var stream = new FileStream(temp, options);
        try
        {
            using (stream)
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            return temp;
        }
        catch { File.Delete(temp); throw; }
    }

    /// <summary>Publish a complete staged snapshot and clean up the temporary file on failure.</summary>
    private static void WriteSnapshot(string target, byte[] data, bool replace)
    {
        var temp = Stage(target, data);
        try { File.Move(temp, target, overwrite: replace); }
        catch { File.Delete(temp); throw; }
    }

    /// <summary>Track the content digest used to detect external changes on the next save.</summary>
    private void SaveFile(string target, byte[] data, bool update, ExportReplacement? replacement = null)
    {
        var digest = SHA256.HashData(data);
        string temp = Stage(target, data);
        SafeFileHandle? staged = null;
        try
        {
            staged = ProjectFileIdentity.Pin(temp);
            RetainedBackup = null;
            if (!update) ExportReplacement.Publish(temp, target, replacement, CancellationToken.None);
            else
            {
                if (new FileInfo(target).LinkTarget != null || !Matches(target))
                    throw new IOException("Project changed outside Oak. Save a new copy.");
                // Check again after replacement to preserve an intervening external edit.
                string backup = temp + ".previous";
                File.Replace(temp, target, backup);
                RetainedBackup = backup;
                if (!Matches(backup))
                    throw new IOException($"Concurrent edit preserved at {backup}. Save a new copy.");
            }
            savedFile?.Dispose();
            // Keep the handle to the renamed file. Reopening by path here could pin
            // a different file if another process replaced the target immediately after us.
            savedFile = staged;
            staged = null;
            SavedPath = target;
            savedDigest = digest;
            if (RetainedBackup is { } old)
            {
                try { File.Delete(old); RetainedBackup = null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch { File.Delete(temp); throw; }
        finally { staged?.Dispose(); }
    }

    /// <summary>Compare the current file contents with the last known digest before overwriting.</summary>
    private bool Matches(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return savedFile != null && ProjectFileIdentity.Same(savedFile, input.SafeFileHandle) &&
            SHA256.HashData(input).AsSpan().SequenceEqual(savedDigest);
    }

    /// <summary>Close the journal using its normal recovery retention policy.</summary>
    public void Dispose() => Close();

    /// <summary>Keep the checkpoint by default. Discard only after an explicit clean close.</summary>
    public void Close(bool discard = false)
    {
        if (closed) return;
        if (discard)
        {
            try { File.Delete(Location(directory, Id)); }
            catch (DirectoryNotFoundException) { }
        }
        savedFile?.Dispose();
        edits.Dispose();
        closed = true;
    }
}
