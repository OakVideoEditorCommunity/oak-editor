using System.Runtime.InteropServices;

namespace Quercus;

[StructLayout(LayoutKind.Sequential)]
internal struct QuercusLoudness
{
    internal double integrated_lufs;
    internal double peak_dbfs;
}

[StructLayout(LayoutKind.Sequential)]
internal struct QuercusLoudnessNormalization
{
    internal double measured_lufs;
    internal double measured_peak_dbfs;
    internal double gain_db;
    internal double linear_gain;
    internal byte peak_clamped;
    internal byte applied;
}

internal static unsafe partial class Native
{
    /// <summary>Request a sequence loudness measurement through the native ABI.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_measure_loudness")]
    internal static partial byte editor_measure_loudness(SessionHandle session, TimeRange* range, QuercusLoudness* @out);

    /// <summary>Normalize the sequence with the supplied native loudness settings.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_normalize_loudness")]
    internal static partial byte editor_normalize_loudness(SessionHandle session, TimeRange* range,
        double target_lufs, byte has_peak_ceiling, double max_true_peak_dbfs, QuercusLoudnessNormalization* @out);

    /// <summary>Normalize an individual clip in its sequence context.</summary>
    [LibraryImport("quercus_engine", EntryPoint = "quercus_editor_normalize_clip_loudness")]
    internal static partial byte editor_normalize_clip_loudness(SessionHandle session, ulong clip,
        double target_lufs, byte has_peak_ceiling, double max_true_peak_dbfs, QuercusLoudnessNormalization* @out);
}
