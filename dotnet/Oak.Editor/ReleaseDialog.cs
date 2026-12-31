using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;

internal sealed partial class Workspace
{
    private readonly CancellationTokenSource updateLifetime = new();

    internal async Task CheckAtStartup()
    {
        if (!preferences.CheckUpdates || windowClosed || App.Smoke) return;
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 1024 * 1024 };
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            var release = await UpdateCheck.Fetch(client, true, updateLifetime.Token,
                message => Console.WriteLine($"Startup update check ({UpdateCheck.Current}): {message}"));
            if (release != null) await NotifyWhenReady(release);
        }
        catch (Exception e) { Console.Error.WriteLine($"Startup update check failed: {e.GetType().Name}"); }
    }

    private async Task NotifyWhenReady(ReleaseNotice release)
    {
        // A file picker or a modal preferences dialog may still own focus.
        // Floating panels are nonmodal and must not suppress notices forever.
        while (!windowClosed && UpdateCheck.ShouldNotify(preferences, release.Version))
        {
            if (!picking && IsEffectivelyEnabled && !OwnedWindows.Any(w => w.IsVisible && w.Tag is not Panels))
            {
                ShowRelease(release);
                return;
            }
            try { await Task.Delay(250, updateLifetime.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private Window ShowRelease(ReleaseNotice release)
    {
        string T(string key) => Labels.Translate("update." + key, key);
        var dialog = new Window { Title = T("title"), Width = 520, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var later = ActionButton(T("later"), dialog.Close);
        later.IsCancel = true;
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        var skip = ActionButton(T("skip"), () =>
        {
            var next = preferences with { SkippedUpdate = release.Version };
            try
            {
                if (!App.Smoke) next.Save(SettingsFile);
                preferences = App.Defaults = next;
                dialog.Close();
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        });
        var download = ActionButton(T("download"), () => { OpenWeb(UpdateCheck.Downloads); dialog.Close(); });
        var actions = new StackPanel { Spacing = 6, Children = {
            error, new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { skip, later, download } }
        } };
        dialog.Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = {
            new TextBlock { Text = T("available").Replace("{current}", UpdateCheck.Current).Replace("{version}", release.Version),
                TextWrapping = TextWrapping.Wrap, MaxHeight = 80 },
            new TextBlock { Text = T("notes") },
            new ScrollViewer { MaxHeight = 280, Content = new SelectableTextBlock {
                Text = release.Notes.Length == 0 ? T("no_notes") : release.Notes, TextWrapping = TextWrapping.Wrap } },
            actions } };
        _ = dialog.ShowDialog(this);
        return dialog;
    }
}
