using System.ComponentModel;
using Quercus;

namespace Oak.Views;

public sealed class ProjectPropertiesModel(ProjectSettings current) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Title => Labels.Translate("ui.MediaBrowser.project_properties", "Project properties");
    public string Accept => Labels.Translate("ui.Cameras.ok", "OK");
    public string Cancel => Labels.Translate("ui.CameraWizard.cancel", "Cancel");
    public string Sequences => Labels.SequenceMenu;
    public string Locate => Labels.Translate("ui.ProjectSettings.locate_media", "Locate media…");
    public string EditSequence => Labels.Translate("ui.ProjectSettings.sequence_properties", "Sequence properties…");
    public string Colour => Labels.Translate("ui.ProjectSettings.colour_and_output", "Colour and output");
    public string Working => Labels.Translate("ui.NewProjectDialog.working_space", "Working space");
    public string GamutLabel => Labels.Translate("ui.ProjectSettings.output_gamut", "Output gamut");
    public string TransferLabel => Labels.Translate("ui.ProjectSettings.output_transfer", "Output transfer");
    public string ConfigHint => Labels.Translate("ui.ProjectSettings.empty_for_bundled_config", "Empty for bundled config");
    public string ConfigLabel => Labels.Translate("ui.ProjectSettings.ocio_configuration_file", "OCIO configuration file");
    public string CacheTitle => Labels.Translate("ui.ProjectSettings.cache", "Cache");
    public string CacheLabel => Labels.Translate("ui.ProjectSettings.cache_location", "Cache location");
    public string PathLabel => Labels.Translate("ui.ProjectSettings.cache_directory", "Cache directory");
    public string Warning => Labels.Translate("ui.ProjectSettings.apply_only_trusted_paths_confirm_external", "Apply only trusted paths. Confirm external OCIO and cache paths again after reopening. Project-relative caches use the default until a copy is saved.");

    public string[] Gamuts { get; } = ["srgb", "displayp3", "bt2020"];
    public string[] Transfers { get; } = ["srgb", "gamma22", "pq", "hlg"];
    public string[] Modes { get; } = [Labels.Translate("ui.ProjectSettings.default", "Default"), Labels.Translate("ui.ProjectSettings.beside_saved_copy", "Beside saved copy"), Labels.Translate("ui.ProjectSettings.custom_directory", "Custom directory")];
    public string? Gamut { get; set; } = current.Gamut;
    public string? Transfer { get; set; } = current.Transfer;
    public string? Config { get; set; } = current.Config;
    public string? CachePath { get; set; } = current.CachePath;
    public bool CustomDirectory => CacheMode == 2;
    private int cacheMode = Math.Clamp(current.CacheMode, 0, 2);
    public int CacheMode
    {
        get => cacheMode;
        set
        {
            if (cacheMode == value) return;
            cacheMode = value;
            PropertyChanged?.Invoke(this, new(nameof(CustomDirectory)));
        }
    }

    internal ProjectSettings BuildSettings()
    {
        if (Gamut == null || Transfer == null) throw new InvalidOperationException(Labels.Select);
        var settings = new ProjectSettings("acescg", Gamut, Transfer, Config?.Trim() ?? "", CacheMode,
            CustomDirectory ? CachePath?.Trim() ?? "" : "");
        settings.Validate();
        return settings;
    }
}

public sealed class TimelineExportModel
{
    public const string FormatName = "timeline-format";
    public string Title => Labels.Translate("ui.ExportDialogs.export_timeline", "Export timeline");
    public string FormatLabel => Labels.Translate("ui.ExportDialogs.timeline_format", "Timeline format");
    public string Notice => Labels.ExchangeNotice;
    public string[] Formats { get; } = ["OTIO", "FCPXML"];
    public int Index { get; set; }
    public string Accept => Labels.Apply;
    public string Cancel => Labels.Discard;
}
