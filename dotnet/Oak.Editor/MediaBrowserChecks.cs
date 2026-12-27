using Avalonia.Controls;
using Avalonia.Input;
using Quercus;

internal sealed partial class Workspace
{
    // Run after the grid has loaded a selected poster in the editor smoke test.
    /// <summary>Check that refreshing the browser preserves reusable controls.</summary>
    private void VerifyBrowserReuse()
    {
        VerifyBrowserRemovalTargets();
        var surface = mediaScroll.Content;
        var poster = posters.Single().Image.Source;
        var button = mediaButtons.Values.Single();
        var menu = button.ContextMenu;
        var selectionBefore = mediaSelection.ToArray();
        ReloadBrowser(document.Sequences, document.Sources);
        if (!ReferenceEquals(surface, mediaScroll.Content) ||
            !ReferenceEquals(poster, posters.Single().Image.Source) ||
            !ReferenceEquals(button, mediaButtons.Values.Single()) ||
            !ReferenceEquals(menu, button.ContextMenu) ||
            !mediaSelection.SetEquals(selectionBefore))
            throw new Exception("Unchanged project bin lost its controls or poster");
        VerifyMediaDrop();
        VerifyBrowserDelete();
        VerifyBinNavigation();
    }

    /// <summary>Exercise dropping project media on timeline tracks.</summary>
    private static void VerifyMediaDrop()
    {
        var video = new Footage(1, "video", 1920, 1080, new(30, 1), new(1, 1), true);
        var audio = video with { Id = 2, Width = 0, Height = 0 };
        var silent = video with { Id = 3, HasAudio = false };
        var unsupported = audio with { Id = 4, HasAudio = false };
        Footage[] mixed = [audio, video];
        // Resolve a test lane by media kind.
        TimelineTrack Track(TrackMedia media, bool locked = false) => new(0, media, 0, [], locked, false, false);
        if (!CanDropMedia(Track(TrackMedia.Video), mixed) || !CanDropMedia(Track(TrackMedia.Audio), mixed) ||
            CanDropMedia(Track(TrackMedia.Video), [audio]) || CanDropMedia(Track(TrackMedia.Audio), [silent]) ||
            CanDropMedia(Track(TrackMedia.Video, true), mixed) || CanDropMedia(Track(TrackMedia.Subtitle), mixed) ||
            CanDropMedia(Track(TrackMedia.Video), []) || CanDropMedia(null, mixed) ||
            CanDropMedia(Track(TrackMedia.Video), [unsupported]))
            throw new Exception("Mixed media drop validation");
    }

    /// <summary>Exercise deletion with browser focus.</summary>
    private void VerifyBrowserDelete()
    {
        var item = binSources.Single();
        var button = mediaButtons[item.Id];
        var tracks = document.Tracks(ActiveSequence.Id)
            .Where(track => track.Blocks.Any(block => block.FootageId == item.Id)).ToArray();
        if (tracks.Length == 0) throw new Exception("Browser delete fixture is unused");
        var changed = tracks.Where(track => !track.Locked).ToArray();
        foreach (var track in changed) Change(() => document.SetTrack(track.Id, TrackSwitch.Locked, true));
        Window? prompt = null;
        try
        {
            button.Focus();
            SendKey(button, Key.Delete, KeyModifiers.None);
            prompt = OwnedWindows.SingleOrDefault(window => window.Title == Local("从项目中移除", "Remove from project"));
            if (prompt == null || document.Sources.All(source => source.Id != item.Id) || !File.Exists(item.Path))
                throw new Exception("Focused media Delete did not preserve a locked source and its file");
        }
        finally
        {
            prompt?.Close();
            foreach (var track in changed) Change(() => document.SetTrack(track.Id, TrackSwitch.Locked, false));
            button.Focus();
        }
    }

    /// <summary>Check which entries a context action will remove.</summary>
    private static void VerifyBrowserRemovalTargets()
    {
        var selection = new HashSet<ulong> { 2, 4 };
        ulong[] order = [1, 2, 3, 4];
        // Compare the resolved targets with the expected IDs.
        void Expect(ulong[] actual, ulong[] expected, string scenario)
        {
            if (!actual.SequenceEqual(expected)) throw new Exception($"Browser removal targets: {scenario}");
        }
        Expect(BrowserMediaTargets(2, selection, order), [2, 4], "preserve selected member");
        Expect(BrowserMediaTargets(3, selection, order), [3], "replace selection for unselected member");
        if (!selection.SetEquals([2UL, 4UL])) throw new Exception("Browser removal changed selection");
    }
}
