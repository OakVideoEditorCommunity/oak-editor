using System.Globalization;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // Each replay is committed as a new version. Walk the original sequence
    // numbers, never the copies appended by this traversal.
    private long historyCursor, historyLimit, previousNativeSteps;
    private bool navigatingHistory;
    // The native stack counts its non-undoable New/Open Project sentinel.
    private static long NativeSteps => Math.Max(0, EditHistory.Position - 1);
    // Logical positions after a branch point need not have consecutive
    // database sequence numbers. Undo itself appends journal commands.
    private readonly Dictionary<long, long> historyRows = [];
    private bool CanUndo => EditHistory.CanUndo || HasWriterLease && historyCursor > 1;
    private bool CanRedo => EditHistory.CanRedo || HasWriterLease && historyCursor + NativeSteps < historyLimit;

    /// <summary>Navigate one entry in the edit journal.</summary>
    private void HistoryStep(bool forward)
    {
        if (forward ? EditHistory.CanRedo : EditHistory.CanUndo)
        {
            navigatingHistory = true;
            try { Change(forward ? document.Redo : document.Undo); }
            finally { navigatingHistory = false; }
        }
        else
            opening = ReplayRevision(forward);
    }

    /// <summary>Restore the requested revision for history navigation.</summary>
    private async Task ReplayRevision(bool forward)
    {
        long desired = historyCursor + (forward ? 1 : -1);
        if (!HasWriterLease || picking || switching || desired < 1 || desired > historyLimit ||
            proxyCancel != null || exports.Count != 0 || extensionToken != null) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            EnsureApplied();
            transport.Stop();
            sequenceViewer.EndOverlay();
            if (!await SaveLive()) return;
            var session = writerSession;
            long before = document.Revision;
            var head = liveRevision;
            var target = targetLibrary!;
            long actual = historyRows.GetValueOrDefault(desired, desired);
            var key = FormattableString.Invariant($"{head.Uuid}/{head.Row}/{head.Sequence}/{actual}");
            byte[] bytes = await RemoteRead(target, "history", key,
                reader => reader.ReadBytes(checked((int)reader.BaseStream.Length)));
            target.Verify();
            if (session != writerSession || liveRevision != head || document.Revision != before || windowClosed)
                throw new IOException(Labels.AiStale);
            CancelAssistantForReset();
            sourceViewer.Clear();
            sequenceViewer.Clear();
            ResetCameras();
            ClearCache();
            await DrainPreview();
            if (session != writerSession || liveRevision != head || document.Revision != before)
                throw new IOException(Labels.AiStale);
            navigatingHistory = true;
            try { document.RestoreRevision(bytes); }
            finally { navigatingHistory = false; }
            historyCursor = desired;
            selected = null;
            selection = inspectedClip = null;
            selectionRevision++;
            editBoundary = null;
            mediaSelection.Clear();
            folderSelection.Clear();
            chosenFolder = null;
            binClipboard = null;
            drawnDocument = null;
            timeline.Load(null, [], default);
            timeline.Thumbnails.ClearImages();
            Refresh();
            await SaveLive();
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    /// <summary>Decode journal records for the history panel.</summary>
    private static void ReadHistory(string path, string value, string destination)
    {
        if (value.Split('/') is not [var uuid, var row, var head, var sequence]) throw new InvalidDataException();
        // Extract a numeric field from the journal representation.
        static long Number(string text) => long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        using var project = EditorSession.OpenRevision(path, new(uuid, Number(row), Number(head)), Number(sequence));
        using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(project.CaptureOve());
        Console.Write("0");
    }
}
