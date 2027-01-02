using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Quercus;

internal sealed partial class Workspace
{
    private TaskCompletionSource? importing;

    private async Task ImportIntoComposition(OakEffects.EffectsView view, string[] files, bool audioOnly, bool relink)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var paths = files.Select(Path.GetFullPath).Distinct(comparer).ToArray();
        var known = new Dictionary<string,Footage>(comparer);
        foreach (var source in document.Sources)
            if (Path.IsPathFullyQualified(source.Path)) known.TryAdd(Path.GetFullPath(source.Path), source);
        var missing = paths.Where(path => !known.ContainsKey(path)).ToArray();
        if (missing.Length > 0)
        {
            var imported = await ImportFiles(missing, showSource:false);
            if (imported.Length != missing.Length) return;
            for (int i = 0; i < missing.Length; ++i) known[missing[i]] = imported[i];
        }
        view.AttachSources(paths.Select(path => known[path]).ToArray(), audioOnly, relink);
    }

    // Keep the edit group on the session thread. A modal owner prevents a
    // second gesture from joining the group while we yield for paint and input.
    private async Task<Footage[]> ImportFiles(string[] paths, TimelineTrack? target = null, long start = 0,
        bool tree = false, bool create = false, Folder? destination = null, bool showSource = true)
    {
        if (paths.Length == 0 || importing != null) return [];
        bool wasPicking = picking;
        picking = true;
        importing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Window? dialog = null;
        bool cancelled = false, finished = false;
        stopImport = () => cancelled = true;
        try
        {
            EnsureApplied();
            transport.Stop();
            sequenceViewer.EndOverlay();
            Func<string, int, int, Task>? progress = null;
            if (tree || paths.Length > 1)
            {
                var file = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
                var bar = new ProgressBar { Height = 8, Minimum = 0, IsIndeterminate = tree };
                var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"),
                    HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
                dialog = new Oak.Views.ImportProgressView { DataContext = new Oak.Views.DialogHeading(Labels.Import) };
                ((Oak.Views.ImportProgressView)dialog).Fields.Children.Insert(0, file);
                ((Oak.Views.ImportProgressView)dialog).Fields.Children.Insert(1, bar);
                ((Oak.Views.ImportProgressView)dialog).Fields.Children.Insert(2, cancel);
                cancel.Click += (_, _) => cancelled = true;
                dialog.Closing += (_, e) => { if (!finished) { e.Cancel = true; cancelled = true; } };
                _ = dialog.ShowDialog(this);
                long next = 0;
                progress = async (path, done, total) =>
                {
                    if (Environment.TickCount64 >= next)
                    {
                        if (total > 0) { bar.Maximum = total; bar.Value = done; }
                        string count = total > 0 ? $"{done}/{total}" : done.ToString();
                        file.Text = $"{count}   {Path.GetFileName(path)}";
                        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                        next = Environment.TickCount64 + 32;
                    }
                    if (cancelled) throw new OperationCanceledException();
                };
            }

            var parent = (destination ?? bins.SelectedItem as Folder)?.Id;
            var previous = preferences.AutoProxy ? document.Sources.Select(s => s.Id).ToHashSet() : null;
            Footage[] items = [];
            int count, skipped = 0;
            if (tree) (count, skipped) = await document.ImportTreeAsync(paths, parent, progress);
            else if (create)
            {
                selection = await document.CreateFromMediaAsync(timeline.MatchSource.IsChecked == true,
                    [], paths, parent, null, progress);
                count = paths.Length;
            }
            else
            {
                items = await document.ImportFilesAsync(paths, parent, selected, target?.Id, start, progress);
                count = items.Length;
            }
            RefreshInspectorEdit(RefreshScope.Project);
            if (showSource && target == null && items.Length == 1) ShowSource(items[0]);
            ReportActivity($"{Labels.Imported}   {count}", Notice.Task);
            if (skipped > 0) status.Text += Labels.Format("avalonia.ImportSkipped", " · Skipped {0}", skipped);
            if (previous != null)
                _ = QueueProxies(document.Sources.Where(s => !previous.Contains(s.Id) && s.Width > 0 && !s.IsStill)
                    .Select(s => s.Id).ToArray());
            return items;
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception error) { ReportActivity(OperationError(error), Notice.Error); }
        finally
        {
            finished = true;
            dialog?.Close();
            picking = wasPicking;
            importing.SetResult();
            stopImport = null;
            importing = null;
        }
        return [];
    }
}
