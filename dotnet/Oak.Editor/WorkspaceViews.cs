using Oak.Application;
using Avalonia.Controls;
using Avalonia.Media;
namespace Oak.Views;

public sealed record MediaPanelModel(string SearchHint)
{
    public string? Query { get; set; }
}

public sealed record AssistantModel(string ModelLabel, string Prompt, IBrush TextBrush, IBrush MutedBrush,
    IBrush ComposerBrush, IBrush BorderBrush, string ShareNodesText)
{
    public string? SessionModel { get; set; }
    public AssistantGrants Grants { get; private set; }
    public event Action? GrantsChanged;
    private void SetGrant(AssistantGrants grant, bool enabled)
    {
        var next = enabled ? Grants | grant : Grants & ~grant;
        if (next == Grants) return;
        Grants = next;
        GrantsChanged?.Invoke();
    }
    public bool ShareProject { get => Grants.HasFlag(AssistantGrants.Project); set => SetGrant(AssistantGrants.Project, value); }
    public bool ShareMedia { get => Grants.HasFlag(AssistantGrants.Media); set => SetGrant(AssistantGrants.Media, value); }
    public bool ShareNodes { get => Grants.HasFlag(AssistantGrants.Nodes); set => SetGrant(AssistantGrants.Nodes, value); }
    public bool AllowEdit { get => Grants.HasFlag(AssistantGrants.Suggest); set => SetGrant(AssistantGrants.Suggest, value); }
    public bool ShareFrame { get => Grants.HasFlag(AssistantGrants.Frame); set => SetGrant(AssistantGrants.Frame, value); }
    public bool ShareAnyFrame { get => Grants.HasFlag(AssistantGrants.AnyFrame); set => SetGrant(AssistantGrants.AnyFrame, value); }
    public bool ShareShots { get => Grants.HasFlag(AssistantGrants.Shots); set => SetGrant(AssistantGrants.Shots, value); }
    public bool AutoEdit { get => Grants.HasFlag(AssistantGrants.Autonomous); set => SetGrant(AssistantGrants.Autonomous, value); }
    public bool ShareSpeech { get => Grants.HasFlag(AssistantGrants.Speech); set => SetGrant(AssistantGrants.Speech, value); }
    public string Welcome => Labels.Translate("ui.AssistantPanel.how_can_i_help", "How can I help?");
    public string Hint => Labels.Translate("ui.AssistantPanel.ask_about_edits_media_or_nodes", "Ask about edits, media or nodes");
    public string ShareFrameText => Labels.Translate("ui.AssistantVision.send_the_sequence_frame_at_the", "Send the sequence frame at the playhead");
    public string ShareAnyFrameText => Labels.Translate("ui.AssistantPanel.always_allow_ai_requests_for_any", "Always allow AI requests for any media or sequence frame");
    public string ShareShotsText => Labels.Translate("ui.AssistantVision.send_sequence_shot_samples_up_to", "Send sequence shot samples (up to 8 frames)");
    public string ShareProjectText => Labels.AiProject;
    public string ShareMediaText => Labels.AiMedia;
    public string ShareSpeechText => Labels.Translate("ui.AssistantPanel.allow_transcript_and_silence_searches_across", "Allow transcript and silence searches across all media and sequences (text and timing only)");
    public string AllowEditText => Labels.AiEdits;
    public string AutoEditText => Labels.Translate("ui.AssistantPanel.autonomous_edit_inspect_all_imported_media", "Autonomous edit · inspect all imported media and any frame, edit the current sequence");
    public string GrantHint => Labels.Translate("ui.AssistantPanel.selections_are_saved_per_endpoint_frames", "Selections are saved per endpoint. Frames require a vision model.");
    public string? Question { get; set; }
}

public partial class Shell : Window
{
    public Shell() => InitializeComponent();
}

public sealed partial class DockLayout : Grid
{
    public DockLayout() => InitializeComponent();
}

public sealed partial class MediaPanel : DockPanel
{
    public MediaPanel() => InitializeComponent();
}

public sealed partial class AssistantView : Grid
{
    public AssistantView() => InitializeComponent();
}

public record DialogModel(string Title,string Accept,string Cancel);
public sealed partial record ExportModel(string Title,string Accept,string Cancel,string Queue) : DialogModel(Title,Accept,Cancel)
{
    public IBrush TextBrush => Panels.Text;
    public string PreviewTitle => Labels.Translate("ui.ExportPreview.sequence_preview", "Sequence preview");
    public string PreviewPosition => Labels.Translate("ui.ExportPreview.preview_position", "Preview position");
    public IBrush SectionBrush => App.Defaults.Light ? Brushes.White : Panels.Header;
    public IBrush Muted => Panels.Muted;
    public string OutputFile => Labels.Translate("ui.ExportDialogs.output_file", "Output file");
    public string Browse => Labels.Translate("ui.ExportDialogs.browse", "Browse…");
    public string FileLabel => Labels.Translate("ui.ExportDialogs.file", "File");
    public string PresetLabel => Labels.Translate("ui.ChannelDialog.preset", "Preset");
    public string FormatLabel => Labels.Translate("ui.ExportDialogs.format", "Format");
    public string RangeLabel => Labels.Translate("ui.ExportDialogs.range", "Range");
    public string OutputTitle => Labels.Translate("ui.ChannelDialog.output", "Output");
    public string ModeLabel => Labels.Translate("ui.ExportDialogs.quality_mode", "Quality mode");
    public string SourceLabel => Labels.Translate("ui.ExportDialogs.match_source", "Match source");
    public string VideoTitle => Labels.Translate("ui.AssistantSetup.video", "Video");
    public string Audio => Labels.Translate("ui.ExportDialogs.export_audio", "Export audio");
    public string CodecLabel => Labels.Translate("ui.ExportDialogs.codec", "Codec");
    public string RateLabel => Labels.Translate("ui.ExportDialogs.target_bit_rate", "Target bit rate");
    public string AudioTitle => Labels.Translate("ui.ExportDialogs.audio", "Audio");
    public string Burn => Labels.Translate("ui.ExportDialogs.burn_visible_captions", "Burn visible captions");
    public string CaptionTitle => Labels.Translate("ui.ExportDialogs.captions", "Captions");
    public string SummaryTitle => Labels.Translate("ui.ExportDialogs.output_summary", "Output summary");
}
public sealed record PreferencesModel(string Title,string Accept,string Cancel,string General,string Proxy,
    string Language,string[] Languages,string Restart,string Directory,string GridLabel,string UpdatesLabel)
    : DialogModel(Title,Accept,Cancel)
{
    private static string T(string key, string zh, string en) => Labels.Translate(key, Labels.Chinese ? zh : en);
    public string ResolutionLabel => PreviewChoices.Label;
    public string[] Resolutions => PreviewChoices.Options;
    public int ResolutionIndex { get; set; }
    public string PreviewProxyLabel => T("preferences.proxy.enable", "使用代理媒体", "Use proxy media");
    public string ProxySizeLabel => T("proxydialog.resolution", "代理分辨率", "Proxy resolution");
    public string ProxyWidthLabel => T("proxydialog.width", "宽度", "Width");
    public string ProxyHeightLabel => T("proxydialog.height", "高度", "Height");
    public string QualityLabel => T("proxydialog.crf", "质量 CRF", "CRF");
    public string AudioLabel => Labels.Translate("ui.Preferences.include_audio", "Include audio");
    public string EnableGeneratedLabel => Labels.Translate("ui.Preferences.enable_newly_generated_proxies", "Enable newly generated proxies");
    public string AutoProxyLabel => Labels.Translate("avalonia.AutoProxy", "Generate proxies on import");
    public string ProxyHelp => Labels.Translate("ui.Preferences.applies_to_future_proxies_custom_dimensions", "Applies to future proxies. Custom dimensions must be even.");
    public string ProfileHint => Labels.Translate("ui.Preferences.leave_blank_for_the_current_monitor", "Leave blank for the current monitor profile");
    public string ProfilePathLabel => T("preferences.color.custom", "自定义 ICC 配置", "Custom ICC profile");
    public string BrowseProfile => T("preferences.color.browse", "浏览…", "Browse…");
    public string DepthLabel => T("preferences.bit_depth.label", "显示位深", "Display bit depth");
    public string RenderTab => T("preferences.section.render", "渲染", "Rendering");
    public string CacheRootLabel => T("preferences.cache.dir", "磁盘缓存目录", "Disk cache directory");
    public string BrowseCache => T("preferences.cache.browse", "浏览", "Browse");
    public string CacheHelp => Labels.Translate("ui.Preferences.for_new_proxies_and_sequence_previews", "For new proxies and sequence previews. Clear to restore the default. Project cache settings take precedence.");
    public string CacheTab => T("preferences.section.cache", "缓存", "Cache");
    public string BackendLabel => T("preferences.storage.backend", "项目库后端", "Library storage backend");
    public string ServiceLabel => T("preferences.storage.service_url", "管理服务地址", "Management service address");
    public string BookmarkLabel => T("preferences.storage.pg_url", "PostgreSQL 地址", "PostgreSQL address");
    public string StorageHelp => Labels.Translate("ui.Preferences.applies_at_next_launch_optionally_save", "Applies at next launch. Optionally save an address without a password.");
    public string TransitionLabel => T("preferences.transition.default", "默认转场时长（秒）", "Default transition length in seconds");
    public string SnapshotLabel => T("preferences.snapshot.interval", "项目库快照间隔（秒）", "Library snapshot interval in seconds");
    public string SnapshotHelp => Labels.Translate("ui.Preferences.zero_takes_a_snapshot_on_every", "Zero takes a snapshot on every changed library save. Autosave still runs every 20 seconds.");
    public string ProjectTab => T("preferences.section.project", "项目", "Project");
    public int SelectedLanguage {get;set;}
    public bool UseProxyMedia { get; set; }
    public bool Audio { get; set; }
    public bool EnableGenerated { get; set; }
    public bool AutoProxy { get; set; }
    public bool UseDisplayProfile { get; set; }
    public string? DisplayProfilePath { get; set; }
    public string? CacheRoot { get; set; }
    public bool GridEnabled {get;set;}
    public bool UpdatesDisabled {get;set;}
}
public sealed record ParameterModel(string Key);

public sealed partial class ProjectPropertiesView : Window
{
    public ProjectPropertiesView() => InitializeComponent();
}

public sealed partial class AudioDevicesView : StackPanel
{
    public AudioDevicesView() => InitializeComponent();
}

public sealed partial class PreferencesView : Window
{
    public PreferencesView() => InitializeComponent();
}

public sealed partial class SequenceExportView : UserControl
{
    public SequenceExportView() => InitializeComponent();
    internal ComboBox Preset => this.FindControl<ComboBox>(DialogNames.ExportPreset)!;
    internal ComboBox Format => this.FindControl<ComboBox>(DialogNames.ExportFormat)!;
    internal ComboBox Range => this.FindControl<ComboBox>(DialogNames.ExportRange)!;
    internal ComboBox Mode => this.FindControl<ComboBox>(DialogNames.ExportMode)!;
    internal TextBox Quality => this.FindControl<TextBox>(DialogNames.ExportQuality)!;
    internal ComboBox Aac => this.FindControl<ComboBox>(DialogNames.ExportAac)!;
    internal CheckBox Captions => this.FindControl<CheckBox>(DialogNames.ExportCaptions)!;
}

public sealed partial class ParameterTemplates : ResourceDictionary
{
    public ParameterTemplates() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
}

public sealed partial class EditorMenu : Menu
{
    public EditorMenu() => InitializeComponent();
}

public sealed record ManagerModel(string Title, string Libraries, string Files, IBrush Muted, IBrush Line,
    IBrush Surface, IBrush Sidebar, IBrush Active, IBrush Danger)
{
    private static string T(string key, string zh, string en) => Labels.Translate("manager." + key, Labels.Chinese ? zh : en);
    public string SearchHint => T("search", "搜索项目名称", "Search projects");
    public string SortHint => T("sort", "排序", "Sort");
    public string[] Orders { get; } = [T("sort.recent", "最近修改", "Recently modified"),
        T("sort.name_asc", "名称（升序）", "Name (A–Z)"), T("sort.name_desc", "名称（降序）", "Name (Z–A)")];
    public event Action? FilterChanged;
    public string? Query
    {
        get;
        set { if (field != value) { field = value; FilterChanged?.Invoke(); } }
    }
    public int SortOrder
    {
        get;
        set { if (value >= 0 && field != value) { field = value; FilterChanged?.Invoke(); } }
    }
}

public sealed partial class ProjectManagerView : Grid
{
    public ProjectManagerView() => InitializeComponent();
}

public sealed class QueueModel
{
    public string Title => Labels.Translate("ui.ExportQueueView.export_queue", "Export queue");
    public string Start => Labels.Translate("ui.ExportQueueView.start_queue", "Start queue");
    public string Cancel => Labels.Translate("ui.ExportQueueView.cancel_job", "Cancel job");
    public string Remove => Labels.Translate("ui.ExportQueueView.remove_from_history", "Remove from history");
    public string Empty => Labels.Translate("ui.ExportQueueView.no_export_jobs", "No export jobs");
    public string Progress => Labels.Translate("ui.ExportQueueView.export_progress", "Export progress");
    public IBrush Surface => App.Defaults.Light ? Brushes.White : Panels.Header;
}

public sealed partial class PanelPalette : ResourceDictionary
{
    public PanelPalette() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
}

public sealed partial class PlaybackDiagnostics : Window
{
    public PlaybackDiagnostics() => InitializeComponent();
}
