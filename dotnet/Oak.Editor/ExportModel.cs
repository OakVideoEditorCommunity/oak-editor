using System.Globalization;
using Quercus;

namespace Oak.Views;

public sealed partial record ExportModel
{
    internal static readonly int[] Rates = [128, 192, 256, 320];
    internal static readonly VideoQualityMode[] QualityModes =
    [
        VideoQualityMode.Crf,
        VideoQualityMode.Cqp,
        VideoQualityMode.Megabits,
        VideoQualityMode.Mebibytes,
    ];

    public int FormatIndex { get; set; }
    public int ModeIndex { get; set; }
    public int RangeIndex { get; set; }
    public int RateIndex { get; set; } = 1;
    public bool IncludeAudio { get; set; } = true;
    public bool IncludeCaptions { get; set; } = true;
    public string? QualityText { get; set; } = "18";
    public string? Destination { get; set; }

    internal ExportPreset SelectedProfile { get; set; }
    internal AudioEncoding SelectedAudio { get; set; } = AudioEncoding.AAC;

    internal (ExportPreset, bool, VideoQuality?, ExportSettings, string?) Validate(
        Rational length, (Rational Start, Rational End)? area)
    {
        if ((uint)RateIndex >= Rates.Length) throw new InvalidOperationException(Labels.Select);
        var preset = SelectedProfile;
        var format = ExportFormat.For(preset);
        var settings = new ExportSettings(format.AudioOnly || IncludeAudio,
            Rates[RateIndex], RangeIndex == 1 ? area : null) { AudioCodec = SelectedAudio };
        bool burn = !format.AudioOnly && IncludeCaptions;
        VideoQuality? quality = null;
        if (ExportFormat.Quality(preset))
        {
            int index = ModeIndex;
            if (index < 0 || index >= QualityModes.Length)
                throw new InvalidOperationException(Labels.Translate("ui.ExportDialogs.select_a_quality_mode", "Select a quality mode."));
            string text = QualityText?.Trim() ?? "";
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) &&
                !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out amount))
                throw new ArgumentException(Labels.Translate("ui.ExportDialogs.enter_a_valid_quality_value", "Enter a valid quality value."));
            quality = new VideoQuality(QualityModes[index], amount);
            VideoQuality.Resolve(preset, quality, settings.Duration(length), settings.IncludeAudio ? settings.AacKbps * 1000 : 0);
        }
        string? target = null;
        if (!string.IsNullOrWhiteSpace(Destination))
        {
            string file = Destination;
            if (!Path.IsPathFullyQualified(file))
                throw new IOException(Labels.Translate("ui.ExportDialogs.enter_an_absolute_path_or_browse", "Enter an absolute path or browse for a file."));
            string ext = EditorSession.ExportExtension(preset);
            if (Path.EndsInDirectorySeparator(file) || Directory.Exists(file))
                throw new IOException(Labels.Translate("ui.Export.specify_a_file_name", "Specify a file name."));
            if (!Path.HasExtension(file)) file += ext;
            target = Path.GetFullPath(file);
            if (!string.Equals(Path.GetExtension(target), ext, StringComparison.OrdinalIgnoreCase))
                throw new IOException(Labels.Format("ui.ExportDialogs.expected_file_extension_0", "Expected file extension {0}", ext));
            if (!Directory.Exists(Path.GetDirectoryName(target)))
                throw new IOException(Labels.Translate("ui.ExportDialogs.output_folder_does_not_exist", "Output folder does not exist."));
        }
        return (preset, burn, quality, settings, target);
    }
}
