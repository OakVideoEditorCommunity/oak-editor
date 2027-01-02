using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Quercus;

internal sealed partial class Workspace
{
    private enum Notice { Info, Warning, Error, Task }
    private Notice nextNotice;
    private readonly System.Collections.ObjectModel.ObservableCollection<string> messages = [];
    private Oak.Views.ActivityView? activity;
    private Action? stopImport;

    private static string OperationError(Exception error)
    {
        Console.Error.WriteLine(error);
        return error switch
        {
            UnauthorizedAccessException => Local("没有访问权限，请检查文件和目录权限。", "Access denied. Check file and folder permissions."),
            FileNotFoundException or DirectoryNotFoundException => Local("找不到文件或目录，请检查路径。", "File or folder not found. Check the path."),
            TimeoutException => Local("操作超时，请稍后重试。", "Operation timed out. Try again later."),
            InvalidDataException => Local("无法读取数据，请检查文件格式和版本。", "Cannot read data. Check the file format and version."),
            IOException when error.GetType() == typeof(IOException) =>
                Local("读写失败，请检查文件权限、可用空间和连接。", "Read or write failed. Check permissions, available space and connectivity."),
            _ => error.Message
        };
    }

    private void ReportActivity(string text, Notice kind)
    {
        nextNotice = kind;
        try { status.Text = text; }
        finally { nextNotice = Notice.Info; }
    }

    private IEnumerable<(string Title, object Id, Action Stop)> RunningJobs()
    {
        if (proxyCancel is { } proxy) yield return (Local("生成代理","Generate proxies"), proxy, proxy.Cancel);
        if (caching is { } cache) yield return (Local("渲染缓存","Render cache"), cache, cache.Cancel);
        if (stopImport is { } stop) yield return (Local("导入素材","Import media"), stop, stop);
        if (copying is { } copy) yield return (Local("传输","Transfer"), copy, copy.Cancel);
        if (assistantCancel != null) yield return (Labels.Ai, assistantCancel, StopAssistant);
        foreach (var job in exportHistory.Where(job => !job.Done))
            yield return ($"{Local("导出","Export")} · {Path.GetFileName(job.Path)} · {job.Progress:P0}", job, () => CancelJob(job));
    }

    private void InstallActivity()
    {
        ActivityButton.Content = Local("任务与消息", "Tasks and messages");
        ActivityButton.Click += (_, _) => ShowActivity();
        var normal = status.Foreground;
        status.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBlock.TextProperty || string.IsNullOrWhiteSpace(status.Text)) return;
            var kind = nextNotice;
            var label = kind switch
            {
                Notice.Warning => Local("警告","Warning"),
                Notice.Error => Local("错误","Error"),
                Notice.Task => Local("任务","Task"),
                _ => Local("信息","Info")
            };
            status.Foreground = kind switch
            {
                Notice.Warning => Brushes.Gold, Notice.Error => Brushes.LightPink,
                Notice.Task => Brushes.LightSkyBlue, _ => normal
            };
            var text = $"{DateTime.Now:HH:mm:ss}  {label}  {status.Text}";
            messages.Insert(0, text);
            if (messages.Count > 200) messages.RemoveAt(200);
            ToolTip.SetTip(status, text);
        };
    }

    private string? probing;

    private async Task<bool> ProbeAll()
    {
        if (probing != null || App.NoOpenFx) return false;
        probing = "";
        App.ProbeResults.Clear();
        ReportActivity(Local("正在独立进程中扫描 OpenFX", "Scanning OpenFX in a separate process"), Notice.Task);
        try
        {
            await Task.Run(() => App.CheckOpenFxStartup());
            ReportActivity(Local("OpenFX 检测完成", "OpenFX scan complete") + $" · {App.ProbeResults.Count}", Notice.Info);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            ReportActivity(Local("OpenFX 检测中断，请在任务与消息中检查插件。", "OpenFX probe interrupted. Check Tasks and messages."), Notice.Error);
            return false;
        }
        finally
        {
            probing = null;
            if (activity != null) ShowBundles(activity);
        }
    }

    private void ShowBundles(Oak.Views.ActivityView view)
    {
        view.Bundles.Children.Clear();
        foreach (var (path, count) in App.ProbeResults.OrderBy(p => p.Value))
        {
            string name = Path.GetFileName(path);
            var row = new WrapPanel { IsEnabled = probing == null };
            row.Children.Add(new TextBlock
            {
                Text = name + " · " + (count < 0 ? Local("探测中断", "Probe interrupted") :
                    count == 0 ? Local("未注册新效果", "No new effects") : count.ToString())
            });
            ToolTip.SetTip(row, path);
            var retry = new Button { Content = Local("单独重新检测", "Probe separately"), IsEnabled = probing == null };
            retry.Click += async (_, _) =>
            {
                if (probing != null) return;
                probing = path;
                ReportActivity(Local("正在独立进程中检测 ", "Probing in a separate process · ") + name, Notice.Task);
                ShowBundles(view);
                try
                {
                    App.ProbeResults[path] = -1;
                    await Task.Run(() => App.CheckOpenFxStartup(path));
                    if (App.ProbeResults[path] > 0)
                        ReportActivity(name + Local(" · 检测通过，重启后重新加载", " · Probe passed, restart to reload"), Notice.Info);
                    else ReportActivity(name + Local(" · 未注册效果", " · No effects registered"), Notice.Warning);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                    ReportActivity(name + Local(" · 独立检测失败", " · Isolated probe failed"), Notice.Error);
                }
                finally
                {
                    probing = null;
                    if (activity != null) ShowBundles(activity);
                }
            };
            row.Children.Add(retry);
            view.Bundles.Children.Add(row);
        }
    }

    private void ShowActivity()
    {
        if (activity != null) { activity.Activate(); return; }
        var view = activity = new Oak.Views.ActivityView { Title = ActivityButton.Content?.ToString() };
        view.Messages.ItemsSource = messages;
        view.Scan.IsVisible = !App.NoOpenFx && (App.CanRetryOpenFx || EditorSession.OpenFxEnabled);
        view.Scan.Content = Local("重新检测", "Rescan");
        view.Scan.Click += async (_, _) => await ProbeAll();
        if (App.CanRetryOpenFx) view.Retry.Content = RetryPluginButton();
        ShowBundles(view);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        void RefreshActivity()
        {
            string signal = sequenceViewer.PreviewSignal switch
            {
                "HDR10" => "HDR10 · Rec.2020",
                "SDR" => "SDR · sRGB / Rec.709",
                _ => Local("未检测到信号","No signal")
            };
            if (sequenceViewer.PreviewDepth > 0) signal += $" · {sequenceViewer.PreviewDepth} bit";
            else signal += Local(" · 位深未知", " · Unknown bit depth");
            string profile = !WindowBackend.SdrOnly ? Local("系统管理","System managed") :
                !preferences.UseDisplayProfile ? Local("应用未加载", "Not loaded by Oak") :
                string.IsNullOrEmpty(preferences.DisplayProfilePath) ? Local("系统默认","System default") :
                Path.GetFileName(preferences.DisplayProfilePath);
            view.Signal.Text = $"{Local("合成工作空间","Compositing")} · ACEScg   |   ICC · {profile}\n" +
                $"{Local("序列预览","Sequence preview")} · {signal}   |   {Labels.PreviewSignal}";
            view.Plugins.Text = "OpenFX · " + (EditorSession.OpenFxEnabled
                ? (App.UseOpenFxWorker ? Local("渲染进程隔离","Isolated rendering") : Local("进程内渲染","In-process rendering"))
                : App.CanRetryOpenFx ? Local("扫描失败","Scan failed") + $" {App.ProbeFailureCode}" : Local("未启用","Disabled"));
            view.Scan.IsEnabled = view.Bundles.IsEnabled = probing == null;
            if (probing == "")
            {
                var current = App.ProbeResults.FirstOrDefault(p => p.Value < 0).Key;
                view.Plugins.Text = $"OpenFX · {App.ProbeResults.Count} · {Path.GetFileName(current)}";
            }
            else if (probing != null) view.Plugins.Text = "OpenFX · " + Local("正在检测 ", "Probing ") + Path.GetFileName(probing);
            else if (App.ProbeResults.Count > 0) view.Plugins.Text += $" · {App.ProbeResults.Count(p => p.Value >= 0)}/{App.ProbeResults.Count}";
            view.Retry.IsVisible = App.CanRetryOpenFx && probing == null;
            var jobs = RunningJobs().ToArray();
            while (view.Jobs.Children.Count > jobs.Length) view.Jobs.Children.RemoveAt(view.Jobs.Children.Count - 1);
            for (int i = 0; i < jobs.Length; i++)
            {
                if (i == view.Jobs.Children.Count)
                {
                    var button = new Button();
                    button.Click += (_, _) =>
                    {
                        var current = RunningJobs().FirstOrDefault(j => ReferenceEquals(j.Id, button.Tag));
                        if (current.Stop != null) Try(current.Stop);
                        RefreshActivity();
                    };
                    view.Jobs.Children.Add(button);
                }
                var row = (Button)view.Jobs.Children[i];
                row.Content = Local("取消", "Cancel") + " · " + jobs[i].Title;
                row.Tag = jobs[i].Id;
            }
        }
        timer.Tick += (_, _) => RefreshActivity();
        view.Closed += (_, _) => { timer.Stop(); activity = null; };
        RefreshActivity();
        view.Show(this);
        timer.Start();
    }
}
