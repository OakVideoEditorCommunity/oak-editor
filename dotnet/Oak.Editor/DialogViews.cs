using Avalonia.Controls;

namespace Oak.Views;

public sealed record DialogHeading(string Title);

public sealed partial class AboutView : Window
{
    public AboutView() => InitializeComponent();
}

public sealed partial class AssistantAccessView : Window
{
    public AssistantAccessView() => InitializeComponent();
}

public sealed partial class AssistantGenerationView : Window
{
    public AssistantGenerationView() => InitializeComponent();
}

public sealed partial class AssistantYoloView : Window
{
    public AssistantYoloView() => InitializeComponent();
}

public sealed partial class CameraWizardView : Window
{
    public CameraWizardView() => InitializeComponent();
}

public sealed partial class CameraInfoView : Window
{
    public CameraInfoView() => InitializeComponent();
}

public sealed partial class CaptionStyleView : Window
{
    public CaptionStyleView() => InitializeComponent();
}

public sealed partial class ChannelRoutingView : Window
{
    public ChannelRoutingView() => InitializeComponent();
}

public sealed partial class EffectsWarningView : Window
{
    public EffectsWarningView() => InitializeComponent();
}

public sealed partial class ReplaceExportView : Window
{
    public ReplaceExportView() => InitializeComponent();
}

public sealed partial class ExportOptionsView : Window
{
    public ExportOptionsView() => InitializeComponent();
}

public sealed partial class RenderQueueView : UserControl
{
    public RenderQueueView() => InitializeComponent();
}

public sealed partial class ExtensionPermissionView : Window
{
    public ExtensionPermissionView() => InitializeComponent();
}

public sealed partial class ImportProgressView : Window
{
    public ImportProgressView() => InitializeComponent();
}

public sealed partial class KeyConflictView : Window
{
    public KeyConflictView() => InitializeComponent();
}

public sealed partial class RemoveLibraryView : Window
{
    public RemoveLibraryView() => InitializeComponent();
}

public sealed partial class LoudnessView : Window
{
    public LoudnessView() => InitializeComponent();
}

public sealed partial class RenameItemView : Window
{
    public RenameItemView() => InitializeComponent();
}

public sealed partial class NewProjectView : Window
{
    public NewProjectView() => InitializeComponent();
    internal TextBox ProjectInput => this.FindControl<TextBox>("project-name")!;
    internal TextBox LibraryInput => this.FindControl<TextBox>("library")!;
    internal TextBox SequenceInput => this.FindControl<TextBox>("sequence-name")!;
    internal TextBox WidthInput => this.FindControl<TextBox>("width")!;
    internal TextBox HeightInput => this.FindControl<TextBox>("height")!;
    internal TextBox NumeratorInput => this.FindControl<TextBox>("numerator")!;
    internal TextBox DenominatorInput => this.FindControl<TextBox>("denominator")!;
}

public sealed partial class PostgresLibraryView : Window
{
    public PostgresLibraryView() => InitializeComponent();
}

public sealed partial class ProjectSwitchView : Window
{
    public ProjectSwitchView() => InitializeComponent();
}

public sealed partial class RecordView : Window
{
    public RecordView() => InitializeComponent();
}

public sealed partial class ReleaseView : Window
{
    public ReleaseView() => InitializeComponent();
}

public sealed partial class NewSequenceView : Window
{
    public NewSequenceView() => InitializeComponent();
    internal TextBox NameInput => this.FindControl<TextBox>("sequence-name")!;
}

public sealed partial class EditSequenceView : Window
{
    public EditSequenceView() => InitializeComponent();
    internal TextBox NameInput => this.FindControl<TextBox>("sequence-name")!;
}

public sealed partial class SpeechView : Window
{
    public SpeechView() => InitializeComponent();
}

public sealed partial class SubtitleImportView : Window
{
    public SubtitleImportView() => InitializeComponent();
}

public sealed partial class TextSettingsView : Window
{
    public TextSettingsView() => InitializeComponent();
}

public sealed partial class TextTargetView : Window
{
    public TextTargetView() => InitializeComponent();
}

public sealed partial class TimelineConfirmationView : Window
{
    public TimelineConfirmationView() => InitializeComponent();
}

public sealed partial class ActivityView : Window
{
    public ActivityView() => InitializeComponent();
}

public sealed partial class CommandPaletteView : Window
{
    public CommandPaletteView() => InitializeComponent();
}

public sealed partial class AssistantSessionsView : Window
{
    public AssistantSessionsView() => InitializeComponent();
}

public sealed partial class FloatingPanelView : Window
{
    public FloatingPanelView() => InitializeComponent();
}

public sealed partial class RemoveMediaView : Window
{
    public RemoveMediaView() => InitializeComponent();
}

public sealed partial class AssistantSetupView : Window
{
    public AssistantSetupView() => InitializeComponent();
}

public partial class TrackAudioView : Window
{
    public TrackAudioView() => InitializeComponent();
}

public partial class StartupRecoveryView : Window
{
    public StartupRecoveryView() => InitializeComponent();
    internal SelectableTextBlock LogPath => this.FindControl<SelectableTextBlock>("log-directory")!;
    internal TextBlock error => this.FindControl<TextBlock>("startup-recovery-error")!;
    internal Button worker => this.FindControl<Button>("restart-worker")!;
    internal Button safeMode => this.FindControl<Button>("restart-safe-mode")!;
}

public sealed record FormatDialogModel(string Title, string Accept, string Cancel, bool Editing)
{
    public string Project => Labels.Translate("manager.new.project_name", Labels.Chinese ? "工程名称" : "Project name");
    public string Library => Labels.Translate("ui.NewProjectDialog.library", "Library");
    public string Initial => Labels.Translate("ui.NewProjectDialog.initial_sequence", "Initial sequence");
    public string Sequence => Labels.Translate("manager.new.sequence_name", Labels.Chinese ? "序列名称" : "Sequence name");
    public string Name => Labels.Name;
    public string Resolution => Labels.Translate("ui.NewProjectDialog.resolution_preset", "Resolution preset");
    public string Rate => Labels.Translate("ui.NewProjectDialog.frame_rate_preset", "Frame rate preset");
    public string Width => Editing ? Labels.Translate("ui.SequencePropertiesDialog.width", "Width") : Labels.Width;
    public string Height => Editing ? Labels.Translate("ui.SequencePropertiesDialog.height", "Height") : Labels.Height;
    public string Numerator => Editing ? Labels.Translate("ui.SequencePropertiesDialog.fps_numerator", "FPS numerator") : Labels.Numerator;
    public string Denominator => Editing ? Labels.Translate("ui.SequencePropertiesDialog.fps_denominator", "FPS denominator") : Labels.Denominator;
    public string Interlaced => Editing ? Labels.Translate("ui.SequencePropertiesDialog.interlaced", "Interlaced") : Labels.Interlaced;
    public string Match => Labels.Translate("ui.SequencePropertiesDialog.match_project_media", "Match project media");
    public string WorkingSpace => Labels.Translate("ui.NewProjectDialog.working_space", "Working space") + " · ACEScg";
}

// Hyphenated names are part of the existing UI automation contract.
// Literal Name attributes would also be used as C# identifiers by the XAML generator.
public static class DialogNames
{
    public const string ProjectName = "project-name";
    public const string Library = "library";
    public const string SequenceName = "sequence-name";
    public const string Width = "width";
    public const string Height = "height";
    public const string Numerator = "numerator";
    public const string Denominator = "denominator";
    public const string LogDirectory = "log-directory";
    public const string StartupRecoveryError = "startup-recovery-error";
    public const string RestartWorker = "restart-worker";
    public const string RestartSafeMode = "restart-safe-mode";
    public const string ExportPreset = "export-preset";
    public const string ExportFormat = "export-format";
    public const string ExportRange = "export-range";
    public const string ExportMode = "export-quality-mode";
    public const string ExportQuality = "export-quality-value";
    public const string ExportAac = "export-aac";
    public const string ExportCaptions = "export-captions";
}

public sealed class RemoteLibraryModel
{
    public string Title => Labels.Translate("ui.PostgresLibraryMenu.window_title", "Remote project library");
    public string ServiceLabel => Labels.Translate("ui.PostgresLibraryMenu.service_address", "Service address");
    public string UserLabel => Labels.Translate("ui.PostgresLibraryMenu.username", "Username");
    public string ServicePasswordLabel => Labels.Translate("ui.PostgresLibraryMenu.password", "Password");
    public string DatabasesLabel => Labels.Translate("ui.PostgresLibraryMenu.database", "Project database");
    public string RememberService => Labels.Translate("ui.PostgresLibraryMenu.remember_service", "Remember service address and password");
    public string AddressLabel => Labels.Translate("ui.PostgresLibraryMenu.library_address", "Library address");
    public string PasswordLabel => Labels.Translate("ui.PostgresLibraryMenu.password_optional", "Password (optional)");
    public string Remember => Labels.Translate("ui.PostgresLibraryMenu.remember", "Remember address and password");
    public string Connect => Labels.Translate("ui.PostgresLibraryMenu.connect", "Connect");
    public string Cancel => Labels.Translate("ui.CameraWizard.cancel", "Cancel");
}
