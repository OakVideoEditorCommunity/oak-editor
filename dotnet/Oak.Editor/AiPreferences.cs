using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Oak.Application;

internal sealed partial class Workspace
{
    private sealed record PlanChoice(string Id, string Label)
    {
        /// <summary>Display the account catalog label while retaining the model slug for inference.</summary>
        public override string ToString() => Label;
    }

    /// <summary>Edit chat, transcription and generation settings together before persisting the
    /// draft.</summary>
    private (TabItem Tab, Func<AiSettings> Draft, Action<AiSettings> Save, Action Cancel, Action Validate, Action<string,AiSettings> Stage, Action<AiSettings> Activate) AiPreferences(
        Window? dialog = null, Button? save = null, TextBlock? error = null)
    {
        // Resolve an AI preference label through the active language pack.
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
        var protocol = new ComboBox
        {
            Tag = "ai-protocol",
            ItemsSource = new[] { "Chat Completions · API Key", "Responses · API Key", "ChatGPT · OAuth 2.0" },
            SelectedIndex = initial.UseChatGpt ? 2 : initial.BaseUrl.TrimEnd('/').EndsWith("/responses", StringComparison.Ordinal) ? 1 : 0
        };
        string loginLabel = T("preferences.ai.login", "使用 ChatGPT 继续", "Continue with ChatGPT");
        var login = new Button { Content = loginLabel };
        var logout = new Button { Content = T("preferences.ai.logout", "退出 ChatGPT", "Sign out of ChatGPT") };
        var account = new WrapPanel { Children = { login, logout } };
        var address = Field(T("preferences.ai.endpoint", "服务地址", "Service URL"), endpoint);
        var secret = Field(T("preferences.ai.api_key", "API 密钥", "API key"), apiKey);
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
                Field(T("preferences.ai.protocol", "接口与授权", "Protocol and authentication"), protocol),
                address, secret, account,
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

        // Discard discovery results tied to a previous service configuration.
        void InvalidateScan()
        {
            scanCancel?.Cancel();
            draftModels.Clear();
            scanned.ItemsSource = Array.Empty<string>();
            note.Text = "";
        }
        CancellationTokenSource? signing = null;
        string? defaultHelp = explanation.Text;
        string? keyModel = initial.UseChatGpt ? Assistant.DefaultModel : initial.EffectiveModel;
        string? planModel = initial.UseChatGpt ? initial.EffectiveModel : "";
        bool plan = initial.UseChatGpt;

        // The account route has no editable URL or API key.
        void UpdateProtocol()
        {
            address.IsVisible = secret.IsVisible = !plan;
            account.IsVisible = plan;
            logout.IsVisible = plan && ChatGptLogin.Current.SignedIn;
            scan.IsEnabled = !plan || ChatGptLogin.Current.SignedIn;
            explanation.Text = plan ? T("preferences.ai.plan", "使用 ChatGPT 套餐额度。登录后请选择模型。", "Use your ChatGPT plan. Choose a model after signing in.")
                : protocol.SelectedIndex == 1 ? T("preferences.ai.responses", "请输入服务根地址或完整的 /responses 地址。", "Enter a base URL or the full /responses URL.") : defaultHelp;
        }
        UpdateProtocol();
        protocol.SelectionChanged += (_, _) =>
        {
            InvalidateScan();
            if (plan) planModel = model.Text;
            else keyModel = model.Text;
            plan = protocol.SelectedIndex == 2;
            model.Text = plan ? planModel : keyModel;
            if (!plan && endpoint.Text is { } url)
            {
                string suffix = protocol.SelectedIndex == 0 ? "/responses" : "/chat/completions";
                if (url.TrimEnd('/').EndsWith(suffix, StringComparison.Ordinal))
                    endpoint.Text = url.TrimEnd('/')[..^suffix.Length];
            }
            UpdateProtocol();
        };
        async Task AccountAsync(bool connect)
        {
            using var stop = new CancellationTokenSource();
            signing = stop;
            InvalidateScan();
            protocol.IsEnabled = logout.IsEnabled = scan.IsEnabled = false;
            login.IsEnabled = connect;
            login.Content = Labels.AiCancel;
            try
            {
                if (connect)
                {
                    await ChatGptLogin.Current.SignInAsync(OpenWeb, stop.Token);
                    if (!stop.IsCancellationRequested) Scan();
                }
                else
                {
                    await ChatGptLogin.Current.SignOutAsync(stop.Token);
                    model.Text = "";
                }
            }
            catch (Exception)
            {
                if (!stop.IsCancellationRequested)
                    note.Text = T("preferences.ai.auth_error", "ChatGPT 授权操作失败，请检查网络和套餐权限。", "ChatGPT authorization failed. Check network and plan access.");
            }
            finally
            {
                login.Content = loginLabel;
                signing = null;
                protocol.IsEnabled = login.IsEnabled = logout.IsEnabled = true;
                UpdateProtocol();
            }
        }
        login.Click += async (_, _) =>
        {
            if (signing != null) signing.Cancel();
            else await AccountAsync(true);
        };
        logout.Click += async (_, _) => await AccountAsync(false);
        endpoint.TextChanging += (_, _) =>
        {
            apiKey.Text = "";
            InvalidateScan();
        };
        apiKey.TextChanging += (_, _) => InvalidateScan();
        scanned.SelectionChanged += (_, _) =>
        {
            if (scanned.SelectedItem is string selected) model.Text = selected;
            else if (scanned.SelectedItem is PlanChoice choice) model.Text = choice.Id;
        };

        // Collect image and video profiles without committing either form.
        GenerationSettings? GenerationDraft() => image == null || video == null
            ? null : new GenerationSettings(image.Draft(), video.Draft());

        // Resolve the entered service and credentials for model discovery or saving.
        AiSettings Draft()
        {
            if (frameLimit.Value is not decimal frames || decimal.Truncate(frames) != frames ||
                requestBudget.Value is not decimal mib || decimal.Truncate(mib) != mib ||
                toolLimit.Value is not decimal tools || decimal.Truncate(tools) != tools)
                throw new ArgumentException(Labels.Translate("ui.Preferences.enter_whole_numbers", "Enter whole numbers"));
            if (plan) return new AiSettings(ChatGptLogin.Endpoint.AbsoluteUri, model.Text)
                { UseChatGpt = true, FrameLimit = (int)frames, RequestBudgetMiB = (int)mib, ToolLimit = (int)tools };
            string url = endpoint.Text ?? "";
            if (protocol.SelectedIndex == 1)
            {
                url = url.Trim().TrimEnd('/');
                if (url.Length == 0) throw new ArgumentException("OAK_AI_BASE_URL");
                if (url.EndsWith("/chat/completions", StringComparison.Ordinal)) url = url[..^"/chat/completions".Length];
                if (!url.EndsWith("/responses", StringComparison.Ordinal)) url += "/responses";
            }
            var resolved = Assistant.ResolveEndpoint(url);
            string key = apiKey.Text?.Trim() ?? "";
            bool fromEnvironment = key.Length == 0 && initial.ApiKeyFromEnvironment;
            if (fromEnvironment) key = initial.CredentialFor(resolved);
            return new(url, model.Text, key, key.Length == 0 ? "" : resolved.AbsoluteUri, fromEnvironment)
                { FrameLimit = (int)frames, RequestBudgetMiB = (int)mib, ToolLimit = (int)tools };
        }

        // Check the draft before making it active.
        void Validate()
        {
            if (plan && (signing != null || string.IsNullOrWhiteSpace(model.Text)))
                throw new ArgumentException(Labels.AiConfig);
            if (GenerationDraft() is { } generation && generation != initialGeneration) GenerationStore.Validate(generation);
        }

        // Discover models without allowing a superseded request to replace current choices.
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
                if (settings.UseChatGpt && models.Count > 0 && !models.Contains(selected)) selected = models[0];
                if (settings.UseChatGpt)
                {
                    var choices = models.Select(id => new PlanChoice(id, service.ModelLabels.GetValueOrDefault(id, id))).ToArray();
                    scanned.ItemsSource = choices;
                    scanned.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selected);
                }
                else
                {
                    scanned.ItemsSource = models.Contains(selected) ? models : models.Prepend(selected).ToArray();
                    scanned.SelectedItem = selected;
                }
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
        // Commit validated settings and refresh the assistant’s service bindings.
        Action? activateSpeech = null;
        void Stage(string folder, AiSettings next)
        {
            activateSpeech = speechDraft?.Stage(folder);
            AiSettingsStore.Save(Path.Combine(folder,AiSettingsStore.FileName), next);
            if (GenerationDraft() is {} gen && gen != initialGeneration)
            {
                // GenerationStore needs the previous endpoint to reject stale credentials.
                string original = Path.Combine(OakPaths.Current.Config,GenerationStore.FileName);
                if (File.Exists(original)) File.Copy(original,Path.Combine(folder,GenerationStore.FileName));
                GenerationStore.Save(OakPaths.Current with { Config=folder }, gen);
            }
        }
        void Save(AiSettings next)
        {
            Validate();
            if (App.Smoke) Activate(next);
            else PreferenceBatch.Publish(OakPaths.Current.Config, folder=>Stage(folder,next), ()=>Activate(next));
        }
        void Activate(AiSettings next)
        {
            var nextGeneration = GenerationDraft();
            if (App.Smoke) speechDraft?.Save();
            scanCancel?.Cancel();
            assistantSessionSettings = App.Smoke ? AiSettingsStore.Resolve(next, assistantSetting) : null;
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
            assistantState.SessionModel = null;
            if (assistantPanel != null) RefreshAssistantConfiguration();
            activateSpeech?.Invoke();
        }
        // Dismiss the draft without applying the edited configuration.
        void Cancel() { signing?.Cancel(); scanCancel?.Cancel(); }
        return (tab, Draft, Save, Cancel, Validate, Stage, Activate);
    }
}
