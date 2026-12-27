using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Oak.Application;

internal sealed partial class Workspace
{
    private (TabItem Tab, Func<AiSettings> Draft, Action<AiSettings> Save, Action Cancel, Action Validate) AiPreferences(
        Window? dialog = null, Button? save = null, TextBlock? error = null)
    {
        string T(string key, string zh, string en) => Labels.Translate(key, Local(zh, en));
        var initial = ReadAssistantSettings();
        var endpoint = new TextBox
        {
            Tag = "ai-base-url", Text = initial.BaseUrl,
            PlaceholderText = Assistant.DefaultBaseUrl + Labels.Translate("ui.AiPreferences.or_chat_completions", " or …/chat/completions")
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
        var frameLimit = new NumericUpDown
        {
            Tag = "ai-frame-limit", Minimum = 1, Maximum = AiSettings.MaxFrames,
            Value = initial.FrameLimit, Increment = 1, FormatString = "0", Width = 150
        };
        var requestBudget = new NumericUpDown
        {
            Tag = "ai-request-budget", Minimum = 1, Maximum = AiSettings.MaxRequestMiB,
            Value = initial.RequestBudgetMiB, Increment = 1, FormatString = "0", Width = 150
        };
        var toolLimit = new NumericUpDown
        {
            Tag = "ai-tool-limit", Minimum = 0, Maximum = int.MaxValue,
            Value = initial.ToolLimit, Increment = 1, FormatString = "0", Width = 150
        };
        var conversation = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(12),
            Children =
            {
                Field(T("preferences.ai.endpoint", "服务地址", "Service URL"), endpoint),
                Field(T("preferences.ai.api_key", "API 密钥", "API key"), apiKey),
                Field(T("preferences.ai.manual_model", "手动输入模型", "Manual model"), model),
                Field(T("preferences.ai.scanned_models", "扫描到的模型", "Scanned models"), scanned),
                scan, note,
                Field(T("preferences.ai.frame_limit", "每次请求图片上限（含历史帧）", "Images per request (including previous frames)"), frameLimit),
                Field(T("preferences.ai.request_budget", "单次请求体上限（MiB，含图片和文字）", "Request body limit (MiB, including images and text)"), requestBudget),
                Field(T("preferences.ai.tool_limit", "每轮其他工具操作上限（0 为不限）", "Other tool operations per round (0 for unlimited)"), toolLimit),
                explanation
            }
        };
        Control content = conversation;
        GenerationProfileForm? image = null;
        GenerationProfileForm? video = null;
        GenerationSettings? initialGeneration = null;
        SpeechDraft? speechDraft = null;
        if (dialog != null && save != null)
        {
            var generation = CreateGenerationForms();
            image = generation.Image;
            video = generation.Video;
            initialGeneration = generation.Initial;
            speechDraft = new SpeechDraft();
            var speech = SpeechSetup(dialog, busy => save.IsEnabled = !busy, () => { }, speechDraft);
            GenerationWorkflowPicker(dialog, image, error ?? note);
            GenerationWorkflowPicker(dialog, video, error ?? note);
            content = new TabControl
            {
                Tag = "ai-assistant-tabs",
                Items =
                {
                    new TabItem { Header = T("preferences.ai.conversation", "对话", "Conversation"), Content = conversation },
                    new TabItem
                    {
                        Header = T("preferences.ai.speech", "语音识别", "Speech recognition"),
                        Content = new StackPanel { Margin = new Thickness(12), Children = { speech } }
                    },
                    new TabItem
                    {
                        Header = T("preferences.generation.image", "图片生成", "Image generation"), Content = image.Content
                    },
                    new TabItem
                    {
                        Header = T("preferences.generation.video", "视频生成", "Video generation"), Content = video.Content
                    }
                }
            };
        }
        var tab = new TabItem
        {
            Header = T("preferences.section.ai", "AI 助手", "AI assistant"), Content = content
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

        GenerationSettings? GenerationDraft() => image == null || video == null
            ? null : new GenerationSettings(image.Draft(), video.Draft());

        AiSettings Draft()
        {
            if (frameLimit.Value is not decimal frames || decimal.Truncate(frames) != frames ||
                requestBudget.Value is not decimal mib || decimal.Truncate(mib) != mib ||
                toolLimit.Value is not decimal tools || decimal.Truncate(tools) != tools)
                throw new ArgumentException(Labels.Translate("ui.Preferences.enter_whole_numbers", "Enter whole numbers"));
            string url = endpoint.Text ?? "";
            var resolved = Assistant.ResolveEndpoint(url);
            string key = apiKey.Text?.Trim() ?? "";
            bool fromEnvironment = key.Length == 0 && initial.ApiKeyFromEnvironment;
            if (fromEnvironment) key = initial.CredentialFor(resolved);
            return new(url, model.Text, key, key.Length == 0 ? "" : resolved.AbsoluteUri, fromEnvironment)
                { FrameLimit = (int)frames, RequestBudgetMiB = (int)mib, ToolLimit = (int)tools };
        }

        void Validate()
        {
            if (GenerationDraft() is { } generation && generation != initialGeneration) GenerationStore.Validate(generation);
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
            Validate();
            var nextGeneration = GenerationDraft();
            scanCancel?.Cancel();
            if (App.Smoke) assistantSessionSettings = AiSettingsStore.Resolve(next, assistantSetting);
            else
            {
                AiSettingsStore.Save(AiSettingsFile, next);
                if (nextGeneration != null && nextGeneration != initialGeneration)
                    GenerationStore.Save(OakPaths.Current, nextGeneration);
                assistantSessionSettings = null;
            }
            speechDraft?.Save();
            if (nextGeneration != null) initialGeneration = nextGeneration;
            assistantScannedModels.Clear();
            assistantScannedModels.AddRange(draftModels);
            // Never carry project access or autonomous editing to a new service.
            if (assistantDisplayedEndpoint != next.Endpoint.AbsoluteUri)
            {
                assistantDisplayedEndpoint = next.Endpoint.AbsoluteUri;
                // Load even before the assistant panel exists so construction
                // later starts from the new service's consent state.
                LoadGrants(assistantDisplayedEndpoint);
            }
            assistantSessionModel = null;
            if (assistantPanel != null) RefreshAssistantConfiguration();
        }
        void Cancel() => scanCancel?.Cancel();
        return (tab, Draft, Save, Cancel, Validate);
    }
}
