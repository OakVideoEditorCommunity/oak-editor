using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Oak.Application;

internal sealed partial class Workspace
{
    private static readonly string[] GenerationImageProviders =
        ["openai", "aliyun", "siliconflow", "gemini", "comfyui", "runway", "replicate", "bfl", "custom"];
    private static readonly string[] GenerationVideoProviders =
        ["openai", "aliyun", "siliconflow", "gemini", "comfyui", "runway", "replicate", "luma", "custom"];

    private sealed class GenerationProfileForm
    {
        private readonly CheckBox enabled;
        private readonly ComboBox provider;
        private readonly TextBox baseUrl;
        private readonly TextBox model;
        private readonly TextBox apiKey;
        private readonly TextBox workflow;
        private readonly TextBox template;
        private readonly StackPanel workflowField;
        private readonly StackPanel templateField;
        private readonly StackPanel fields;

        public Button Browse { get; }
        public TextBox Workflow => workflow;

        /// <summary>Build controls for a single media generation profile.</summary>
        public GenerationProfileForm(GenerationProfile? initial, bool video,
            Func<string, string, string, string> text, string prefix, string title)
        {
            enabled = new CheckBox
            {
                Tag = prefix + "-enabled",
                Content = text("preferences.generation.enable", "启用", "Enabled"),
                IsChecked = initial != null
            };
            string[] providers = video ? GenerationVideoProviders : GenerationImageProviders;
            provider = new ComboBox
            {
                Tag = prefix + "-provider",
                ItemsSource = providers,
                ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((id, _) =>
                    new TextBlock { Text = id switch
                    {
                        "openai" => "OpenAI",
                        "aliyun" => text("preferences.generation.aliyun", "阿里云百炼", "Alibaba Cloud"),
                        "siliconflow" => "SiliconFlow",
                        "gemini" => "Google Gemini",
                        "comfyui" => "ComfyUI",
                        "runway" => "Runway",
                        "replicate" => "Replicate",
                        "bfl" => "Black Forest Labs (FLUX)",
                        "luma" => "Luma Dream Machine",
                        "custom" => text("preferences.generation.custom", "自定义接口", "Custom API"),
                        _ => id
                    }}),
                SelectedItem = initial?.Provider is { Length: > 0 } initialProvider && providers.Contains(initialProvider)
                    ? initialProvider : "openai",
                MinWidth = 180
            };
            baseUrl = new TextBox { Tag = prefix + "-base-url", Text = initial?.BaseUrl ?? "" };
            model = new TextBox { Tag = prefix + "-model", Text = initial?.Model ?? "" };
            apiKey = new TextBox
            {
                Tag = prefix + "-api-key", Text = initial?.ApiKey ?? "", PasswordChar = '●',
                PlaceholderText = text("preferences.generation.key_hint",
                    "留空表示未配置；更改服务或地址后需重新输入",
                    "Leave blank for none; re-enter after changing provider or address")
            };
            workflow = new TextBox
            {
                Tag = prefix + "-workflow", Text = initial?.Workflow ?? "",
                PlaceholderText = text("preferences.generation.workflow_hint",
                    "ComfyUI API JSON 文件路径", "Path to a ComfyUI API JSON file")
            };
            Browse = new Button
            {
                Tag = prefix + "-workflow-browse",
                Content = text("preferences.generation.browse", "浏览…", "Browse…")
            };
            workflowField = Field(text("preferences.generation.workflow", "工作流文件", "Workflow file"),
                Row(workflow, Browse));
            template = new TextBox
            {
                Tag = prefix + "-template",
                Text = initial is { Provider: "custom" } ? initial.Workflow ?? "" : "",
                AcceptsReturn = true,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MinHeight = 180,
                MaxHeight = 240,
                FontSize = 12,
                PlaceholderText = text("preferences.generation.template_hint",
                    "自定义 API JSON 模板", "Custom API JSON template")
            };
            var resetTemplate = new Button
            {
                Tag = prefix + "-template-reset",
                Content = text("preferences.generation.reset_template", "重置示例", "Reset example")
            };
            var templateHelp = new TextBlock
            {
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = text("preferences.generation.template_help",
                    "JSON 模板：auth 为 bearer、none 或自定义请求头（如 X-API-Key，可加 prefix）；path 为相对路径；body 可整体使用 {{model}}、{{prompt}}、{{width}}、{{height}}、{{seconds}}、{{ratio}}、{{reference}}、{{base64}} 占位符；result 为结果路径；format 为 url、base64 或 binary；poll 可选（id、path、status、success、failure、interval）。缺少参考图时省略对应属性，模板中不要填写密钥。",
                    "JSON template: auth is bearer, none or a custom header name (e.g. X-API-Key, with optional prefix); path is relative; body uses whole-value placeholders {{model}}, {{prompt}}, {{width}}, {{height}}, {{seconds}}, {{ratio}}, {{reference}} and {{base64}}; result is a result path; format is url, base64 or binary; optional poll has id, path, status, success, failure and interval. Properties with an absent reference are omitted; never put API keys in the template.")
            };
            templateField = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    Field(text("preferences.generation.template", "模板", "Template"), template),
                    resetTemplate, templateHelp
                }
            };
            fields = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Field(text("preferences.generation.provider", "服务商", "Provider"), provider),
                    Field(text("preferences.generation.base_url", "API 根地址", "API root"), baseUrl),
                    Field(text("preferences.generation.model", "模型", "Model"), model),
                    Field(text("preferences.generation.api_key", "API 密钥", "API key"), apiKey),
                    workflowField,
                    templateField
                }
            };
            var root = new StackPanel
            {
                Spacing = 10, Margin = new Thickness(12),
                Children =
                {
                    enabled, fields,
                    new TextBlock
                    {
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                        Text = text("preferences.generation.endpoint_help",
                            "API 根地址需包含版本路径；ComfyUI 填服务器根地址，阿里云到 /api/v1，Gemini 到 /v1beta，自定义可填任意 HTTPS 或本机 HTTP 根地址。地址不能包含凭据、查询或片段。更改服务或地址会清除密钥。ComfyUI 工作流支持字符串占位符 {{prompt}}、{{image}} 和数字占位符 {{width}}、{{height}}、{{seconds}}。",
                            "The API root includes the version path; ComfyUI uses its server root, Aliyun ends with /api/v1, Gemini ends with /v1beta, and custom accepts any HTTPS or loopback HTTP root. URLs cannot contain credentials, queries or fragments. Changing the provider or address clears the key. ComfyUI workflows support string placeholders {{prompt}}, {{image}} and numeric placeholders {{width}}, {{height}}, {{seconds}}.")
                    }
                }
            };
            Content = root;
            enabled.IsCheckedChanged += (_, _) => fields.IsEnabled = enabled.IsChecked == true;
            fields.IsEnabled = enabled.IsChecked == true;
            UpdateProvider();
            // Refresh provider-specific fields when the adapter changes.
            void UpdateProvider()
            {
                string selected = provider.SelectedItem as string ?? "openai";
                string defaultRoot = DefaultGenerationBaseUrl(selected, video);
                baseUrl.PlaceholderText = defaultRoot.Length > 0
                    ? defaultRoot
                    : text("preferences.generation.custom_root_hint", "https://api.example.com/v1", "https://api.example.com/v1");
                if (string.IsNullOrWhiteSpace(baseUrl.Text) && defaultRoot.Length > 0) baseUrl.Text = defaultRoot;
                string defaultModel = DefaultGenerationModel(selected, video);
                if (string.IsNullOrWhiteSpace(model.Text) && defaultModel.Length > 0) model.Text = defaultModel;
                workflowField.IsVisible = selected == "comfyui";
                templateField.IsVisible = selected == "custom";
                if (selected == "custom" && string.IsNullOrWhiteSpace(template.Text))
                    template.Text = GenerationAdapter.Example(video);
                bool optionalModel = selected is "comfyui" or "custom";
                model.PlaceholderText = optionalModel
                    ? text("preferences.generation.model_optional", "可选", "Optional")
                    : text("preferences.generation.model_hint", "模型名称", "Model name");
                apiKey.PlaceholderText = selected == "comfyui"
                    ? text("preferences.generation.key_optional", "本机服务通常留空", "Usually blank for local servers")
                    : text("preferences.generation.key_hint",
                        "留空表示未配置；更改服务或地址后需重新输入",
                        "Leave blank for none; re-enter after changing provider or address");
            }
            resetTemplate.Click += (_, _) => template.Text = GenerationAdapter.Example(video);
            provider.SelectionChanged += (_, _) =>
            {
                apiKey.Text = ""; baseUrl.Text = ""; model.Text = "";
                UpdateProvider();
            };
            baseUrl.TextChanging += (_, _) => apiKey.Text = "";
            AutomationProperties.SetName(root, title);
        }

        public Control Content { get; }

        /// <summary>Read pending changes without saving credentials.</summary>
        public GenerationProfile? Draft()
        {
            if (enabled.IsChecked != true) return null;
            string selected = provider.SelectedItem as string ?? "openai";
            return new(selected, baseUrl.Text ?? "", model.Text ?? "", apiKey.Text ?? "",
                selected switch
                {
                    "comfyui" => workflow.Text ?? "",
                    "custom" => template.Text ?? "",
                    _ => ""
                });
        }

        // Defaults use native roots for both media types; saved profiles keep their stored URLs,
        // including legacy OpenAI-compatible roots.
        /// <summary>Suggest the service root for the selected adapter.</summary>
        private static string DefaultGenerationBaseUrl(string provider, bool video) => provider switch
        {
            "openai" => "https://api.openai.com/v1",
            "siliconflow" => "https://api.siliconflow.cn/v1",
            "aliyun" => "https://dashscope.aliyuncs.com/api/v1",
            "gemini" => "https://generativelanguage.googleapis.com/v1beta",
            "comfyui" => "http://127.0.0.1:8188",
            "runway" => "https://api.dev.runwayml.com/v1",
            "replicate" => "https://api.replicate.com/v1",
            "bfl" => "https://api.bfl.ai/v1",
            "luma" => "https://api.lumalabs.ai/dream-machine/v1",
            _ => ""
        };

        /// <summary>Suggest a model for the provider and media kind.</summary>
        private static string DefaultGenerationModel(string provider, bool video) => provider switch
        {
            "runway" => video ? "gen4.5" : "gen4_image",
            "replicate" => video ? "kwaivgi/kling-v2.1-master" : "black-forest-labs/flux-schnell",
            "bfl" => "flux-2-pro",
            "luma" => "ray-2",
            _ => ""
        };
    }

    /// <summary>Create separate image and video profile editors.</summary>
    private (GenerationProfileForm Image, GenerationProfileForm Video, GenerationSettings Initial) CreateGenerationForms()
    {
        // Resolve labels from the active language.
        string T(string key, string zh, string en) => Labels.Translate(key, Local(zh, en));
        var initial = App.Smoke ? new GenerationSettings(null, null) : GenerationStore.Load(OakPaths.Current);
        var image = new GenerationProfileForm(initial.Image, false, T,
            "generation-image", T("preferences.generation.image", "图片生成", "Image generation"));
        var video = new GenerationProfileForm(initial.Video, true, T,
            "generation-video", T("preferences.generation.video", "视频生成", "Video generation"));
        return (image, video, initial);
    }

    /// <summary>Let the user select a local generation workflow.</summary>
    private void GenerationWorkflowPicker(Window dialog, GenerationProfileForm form, TextBlock error)
    {
        form.Browse.Click += async (_, _) =>
        {
            try
            {
                using var file = (await dialog.StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = Labels.Translate("preferences.generation.choose_workflow",
                        Local("选择 ComfyUI API JSON", "Choose ComfyUI API JSON")),
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("ComfyUI API JSON") { Patterns = ["*.json", "*.JSON"] }]
                })).FirstOrDefault();
                if (file != null)
                    form.Workflow.Text = file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
    }
}
