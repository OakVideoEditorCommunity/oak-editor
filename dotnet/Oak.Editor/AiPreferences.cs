using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Oak.Application;

internal sealed partial class Workspace
{
    private (TabItem Tab, Func<AiSettings> Draft, Action<AiSettings> Save, Action Cancel) AiPreferences()
    {
        string T(string key, string zh, string en) => Labels.Translate(key, Local(zh, en));
        var initial = ReadAssistantSettings();
        var endpoint = new TextBox
        {
            Tag = "ai-base-url", Text = initial.BaseUrl,
            PlaceholderText = Assistant.DefaultBaseUrl + Local(" 或 …/chat/completions", " or …/chat/completions")
        };
        var apiKey = new TextBox
        {
            Tag = "ai-api-key", Text = initial.ApiKeyFromEnvironment ? "" : initial.ApiKey, PasswordChar = '●',
            PlaceholderText = T("preferences.ai.key_hint", "留空则不配置；更改服务后需重新输入", "Leave blank for no key; re-enter it after changing the service")
        };
        var model = new TextBox { Tag = "ai-model", Text = initial.EffectiveModel };
        var scanned = new ComboBox { Tag = "ai-models", ItemsSource = new[] { initial.EffectiveModel },
            SelectedItem = initial.EffectiveModel, MinWidth = 220 };
        var scan = new Button { Tag = "ai-scan-models", Content = T("preferences.ai.scan", "扫描模型", "Scan models") };
        var note = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var explanation = new TextBlock
        {
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text = T("preferences.ai.explanation",
                "支持 OpenAI 兼容服务地址或完整的 chat/completions 地址。仅允许 HTTPS，或本机 HTTP。密钥按服务地址绑定；扫描使用 GET models。OAK_AI_* 环境变量仍可用于未保存的配置。",
                "Enter an OpenAI-compatible base URL or a full chat/completions URL. HTTPS and loopback HTTP are supported. Keys are bound to the service URL; scanning uses GET models. OAK_AI_* environment variables remain available for unsaved configurations.")
        };
        var tab = new TabItem
        {
            Header = T("preferences.section.ai", "AI 助手", "AI assistant"),
            Content = new StackPanel
            {
                Spacing = 10, Margin = new Thickness(12),
                Children =
                {
                    Field(T("preferences.ai.endpoint", "服务地址", "Service URL"), endpoint),
                    Field(T("preferences.ai.api_key", "API 密钥", "API key"), apiKey),
                    Field(T("preferences.ai.manual_model", "手动输入模型", "Manual model"), model),
                    Field(T("preferences.ai.scanned_models", "扫描到的模型", "Scanned models"), scanned),
                    Row(scan), note, explanation
                }
            }
        };
        // TextChanged is deferred. Bind credentials synchronously before any scan or save.
        var draftModels = new List<string>();
        try
        {
            if (assistantDisplayedEndpoint == initial.Endpoint.AbsoluteUri)
                draftModels.AddRange(assistantScannedModels);
        }
        catch (ArgumentException) { /* Let the user correct an invalid environment URL. */ }
        CancellationTokenSource? scanCancel = null;

        void InvalidateScan()
        {
            scanCancel?.Cancel();
            draftModels.Clear();
            scanned.ItemsSource = Array.Empty<string>();
            note.Text = "";
        }
        endpoint.TextChanging += (_, _) =>
        {
            apiKey.Text = "";
            InvalidateScan();
        };
        apiKey.TextChanging += (_, _) => InvalidateScan();
        scanned.SelectionChanged += (_, _) =>
        {
            if (scanned.SelectedItem is string selected) model.Text = selected;
        };

        AiSettings Draft()
        {
            string url = endpoint.Text ?? "";
            var resolved = Assistant.ResolveEndpoint(url);
            string key = apiKey.Text?.Trim() ?? "";
            bool fromEnvironment = key.Length == 0 && initial.ApiKeyFromEnvironment;
            if (fromEnvironment) key = initial.CredentialFor(resolved);
            return new(url, model.Text, key, key.Length == 0 ? "" : resolved.AbsoluteUri, fromEnvironment);
        }

        async void Scan()
        {
            if (scanCancel != null) { scanCancel.Cancel(); return; }
            AiSettings settings;
            try { settings = Draft(); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                note.Text = Labels.AiConfig;
                return;
            }
            using var stop = new CancellationTokenSource();
            scanCancel = stop;
            string scanLabel = T("preferences.ai.scan", "扫描模型", "Scan models");
            scan.Content = Labels.AiCancel;
            AutomationProperties.SetName(scan, Labels.AiCancel);
            note.Text = T("preferences.ai.scanning", "正在扫描模型…", "Scanning models…");
            try
            {
                using var service = new Assistant(settings, assistantTransport());
                var models = await service.ScanModelsAsync(stop.Token);
                if (stop.IsCancellationRequested) return;
                draftModels.Clear();
                draftModels.AddRange(models);
                string selected = model.Text ?? Assistant.DefaultModel;
                scanned.ItemsSource = models.Contains(selected) ? models : models.Prepend(selected).ToArray();
                scanned.SelectedItem = selected;
                note.Text = models.Count == 0
                    ? T("preferences.ai.no_models", "服务未返回模型，仍可手动输入。", "The service returned no models; manual entry is still available.")
                    : T("preferences.ai.scan_done", "已更新模型列表。也可继续手动输入。", "Model list updated. Manual entry remains available.");
            }
            catch (OperationCanceledException)
            {
                note.Text = stop.IsCancellationRequested ? Labels.Cancelled :
                    T("preferences.ai.scan_failed", "扫描失败，请检查服务地址、密钥和网络。", "Scan failed. Check the service URL, key and network.");
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { note.Text = Labels.AiConfig; }
            catch (Exception)
            {
                note.Text = T("preferences.ai.scan_failed", "扫描失败，请检查服务地址、密钥和网络。",
                    "Scan failed. Check the service URL, key and network.");
            }
            finally
            {
                scanCancel = null;
                scan.Content = scanLabel;
                AutomationProperties.SetName(scan, scanLabel);
            }
        }

        scan.Click += (_, _) => Scan();
        AutomationProperties.SetName(scan, scan.Content as string ?? "");
        void Save(AiSettings next)
        {
            scanCancel?.Cancel();
            if (App.Smoke) assistantSessionSettings = AiSettingsStore.Resolve(next, assistantSetting);
            else
            {
                AiSettingsStore.Save(AiSettingsFile, next);
                assistantSessionSettings = null;
            }
            assistantScannedModels.Clear();
            assistantScannedModels.AddRange(draftModels);
            assistantSessionModel = null;
            // Refresh must see the old endpoint so it sets the new one and calls
            // LoadGrants for it: pre-assigning assistantDisplayedEndpoint here makes
            // the refresh look current and skip loading the saved grants. The
            // dialog-scanned models have to survive that refresh too, because an
            // endpoint change clears them.
            if (assistantPanel != null) RefreshAssistantConfiguration(preserveScannedModels: true);
        }
        void Cancel() => scanCancel?.Cancel();
        return (tab, Draft, Save, Cancel);
    }
}
