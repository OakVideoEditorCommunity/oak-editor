using Avalonia.Controls;
using Oak.Application;
using Quercus;

internal sealed partial class Viewer
{
    // Null means the user has not chosen a resolution yet. Keep explicit
    // choices across clips, independently for originals and proxy media.
    private int? originalChoice, proxyChoice;
    private (int Width, int Height)? proxySize;
    private int divisor = 1;

    /// <summary>Discard queued frames before deriving the render raster from the proxy and display
    /// divisor.</summary>
    private void ConfigureRaster()
    {
        DiscardUpcoming();
        fpsMeter.Reset();
        var (w, h) = proxySize ?? (inputWidth, inputHeight);
        divisor = (proxySize.HasValue ? proxyChoice : originalChoice)
            ?? App.Defaults.PreviewDivisor ?? PreviewSurface.DefaultDivisor(w, h, proxySize.HasValue);
        (width, height) = PreviewSurface.Size(w, h, divisor);
        UpdatePlaneGeometry();
        ResetDiagnostics();
    }

    internal void ResetResolution()
    {
        originalChoice = proxyChoice = null;
        if (document == null || !hasVideo) return;
        DropRegion();
        ConfigureRaster();
        Redraw();
    }

    /// <summary>Change preview resolution without carrying old-size frames across the switch.</summary>
    internal void ChangeProxy((int, int)? size)
    {
        proxySize = size;
        DropRegion();
        if (hasVideo) ConfigureRaster();
        Redraw();
    }

    /// <summary>Build the mutually exclusive playback resolution choices.</summary>
    internal MenuItem ResolutionOptions()
    {
        var menu = new MenuItem();
        foreach (var (scale, key, fallback) in new[] { (1, "full", "Full"), (2, "half", "1/2"), (4, "quarter", "1/4") })
        {
            var item = new MenuItem { Header = Labels.Translate("viewer.context.res_" + key, fallback),
                ToggleType = MenuItemToggleType.CheckBox };
            item.Click += (_, _) =>
            {
                if (proxySize.HasValue) proxyChoice = scale;
                else originalChoice = scale;
                if (document != null && hasVideo && divisor != scale)
                {
                    DropRegion();
                    ConfigureRaster();
                    Redraw();
                }
                Sync();
            };
            menu.Items.Add(item);
        }
        // Reflect the active divisor when reopening the menu.
        void Sync()
        {
            menu.Header = Labels.Translate("viewer.context.playback_resolution", "Display Resolution");
            for (int i = 0; i < menu.Items.Count; i++)
                ((MenuItem)menu.Items[i]!).IsChecked = divisor == (1 << i);
        }
        menu.SubmenuOpened += (_, _) => Sync();
        Sync();
        return menu;
    }

    /// <summary>Include presentation rate controls only for views that support them.</summary>
    private ContextMenu ResolutionMenu(bool presentationFps)
    {
        var menu = new ContextMenu { Items = { ResolutionOptions(), DiagnosticsItem() } };
        if (presentationFps) AddPresentationFpsItems(menu);
        return menu;
    }
}

internal sealed partial class Workspace
{
    // Proxy presets can differ from the file actually attached. Inspect the
    // proxy once per file revision, never as part of the playback loop.
    private readonly Dictionary<string, (long Stamp, long Length, int Width, int Height)> proxySizes = [];

    /// <summary>Apply proxy selection to the source viewer.</summary>
    private (int, int)? SourceProxy(ulong id)
    {
        var info = document.Proxy(id);
        sourceViewer.DescribeProxies(id, preferences.UseProxyMedia, document.IsStillSource(id) ? [] : [info]);
        if (!preferences.UseProxyMedia || info is not { Enabled: true, State: ProxyState.Ready }) return null;
        try
        {
            var file = new FileInfo(info.Path);
            if (!file.Exists) return null;
            if (!proxySizes.TryGetValue(info.Path, out var size) ||
                size.Stamp != file.LastWriteTimeUtc.Ticks || size.Length != file.Length)
            {
                using var decoder = new VideoDecoder(info.Path);
                using var frame = decoder.DecodeRgbaFloat(new(0, 1));
                proxySizes[info.Path] = size = (file.LastWriteTimeUtc.Ticks, file.Length, frame.Width, frame.Height);
            }
            return (size.Width, size.Height);
        }
        catch (Exception error) { status.Text = error.Message; return null; }
    }

    // A sequence always composites into its own raster. A mixed timeline
    // keeps one working size through cuts, transitions, graphics and caches.
    /// <summary>Reconfigure sequence playback for the chosen proxy policy.</summary>
    private (int, int)? SequenceProxy(Sequence seq, IReadOnlyList<TimelineTrack> tracks)
    {
        var ids = tracks.Where(t => t.Media == TrackMedia.Video && !t.Muted)
            .SelectMany(t => t.Blocks).Where(b => b.Enabled && b.FootageId.HasValue)
            .Select(b => b.FootageId!.Value).Distinct().ToArray();
        var proxies = ids.Select(id => document.Proxy(id)).ToArray();
        sequenceViewer.DescribeProxies(seq.Id, preferences.UseProxyMedia, proxies.Where((_, i) => !document.IsStillSource(ids[i])));
        return preferences.UseProxyMedia && ids.Length > 0 && proxies.All(info => info is { Enabled: true, State: ProxyState.Ready })
            ? (seq.Width, seq.Height) : null;
    }
}
