namespace Quercus;

public enum LoudnessScope { Sequence, SelectedClip }

public enum LoudnessPreset
{
    Streaming = 0,
    Podcast = 1,
    BroadcastEbu = 2,
    BroadcastAtsc = 3,
    Custom = 4
}

public readonly record struct LoudnessMeasurement(double IntegratedLufs, double PeakDbfs)
{
    public bool IsFinite => double.IsFinite(IntegratedLufs) && double.IsFinite(PeakDbfs);
}

public readonly record struct LoudnessNormalization(double MeasuredLufs, double MeasuredPeakDbfs,
    double GainDb, double LinearGain, bool PeakClamped, bool Applied);

public sealed class LoudnessOptions
{
    public const double MinimumTargetLufs = -36;
    public const double MaximumTargetLufs = -6;
    public const double MinimumTruePeakDbfs = -6;
    public const double MaximumTruePeakDbfs = 0;

    public static IReadOnlyList<LoudnessPreset> Presets { get; } = Array.AsReadOnly(new[]
    {
        LoudnessPreset.Streaming,
        LoudnessPreset.Podcast,
        LoudnessPreset.BroadcastEbu,
        LoudnessPreset.BroadcastAtsc,
        LoudnessPreset.Custom
    });

    /// <summary>Initialize loudness settings for the available editing scope.</summary>
    public LoudnessOptions(bool hasSelectedClip) => HasSelectedClip = hasSelectedClip;

    public bool HasSelectedClip { get; }
    public LoudnessScope Scope { get; private set; } = LoudnessScope.Sequence;
    public LoudnessPreset Preset { get; private set; } = LoudnessPreset.Streaming;
    public double TargetLufs { get; private set; } = -14;
    public bool TruePeakEnabled { get; private set; } = true;
    public double MaxTruePeakDbfs { get; private set; } = -1;
    public double? PeakCeiling => TruePeakEnabled ? MaxTruePeakDbfs : null;

    /// <summary>Choose clip or sequence normalization.</summary>
    public void SelectScope(LoudnessScope scope)
    {
        if (!Enum.IsDefined(scope)) throw new ArgumentOutOfRangeException(nameof(scope));
        if (scope == LoudnessScope.SelectedClip && !HasSelectedClip)
            throw new InvalidOperationException("No clip selected");
        Scope = scope;
    }

    /// <summary>Apply the preset’s target and peak settings together.</summary>
    public void SelectPreset(LoudnessPreset preset)
    {
        if (!Enum.IsDefined(preset)) throw new ArgumentOutOfRangeException(nameof(preset));
        Preset = preset;
        if (preset == LoudnessPreset.Custom) return;
        (TargetLufs, MaxTruePeakDbfs) = preset switch
        {
            LoudnessPreset.Streaming => (-14d, -1d),
            LoudnessPreset.Podcast => (-16d, -1d),
            LoudnessPreset.BroadcastEbu => (-23d, -1d),
            LoudnessPreset.BroadcastAtsc => (-24d, -2d),
            _ => throw new ArgumentOutOfRangeException(nameof(preset))
        };
        TruePeakEnabled = true;
    }

    /// <summary>Set the desired integrated loudness in LUFS.</summary>
    public void SetTargetLufs(double value)
    {
        ValidateTarget(value, nameof(value));
        TargetLufs = value;
        Preset = LoudnessPreset.Custom;
    }

    /// <summary>Enable or disable the optional peak constraint.</summary>
    public void SetTruePeakEnabled(bool enabled)
    {
        TruePeakEnabled = enabled;
        Preset = LoudnessPreset.Custom;
    }

    /// <summary>Set the true-peak ceiling in dBFS.</summary>
    public void SetMaxTruePeakDbfs(double value)
    {
        ValidatePeak(value, nameof(value));
        MaxTruePeakDbfs = value;
        Preset = LoudnessPreset.Custom;
    }

    /// <summary>Validate loudness and any active peak limit together.</summary>
    public static void ValidateTargets(double targetLufs, double? maxTruePeakDbfs)
    {
        ValidateTarget(targetLufs, nameof(targetLufs));
        if (maxTruePeakDbfs is { } ceiling) ValidatePeak(ceiling, nameof(maxTruePeakDbfs));
    }

    /// <summary>Check the supported integrated loudness range.</summary>
    private static void ValidateTarget(double value, string name)
    {
        if (!double.IsFinite(value) || value < MinimumTargetLufs || value > MaximumTargetLufs)
            throw new ArgumentOutOfRangeException(name, $"Target loudness must be [{MinimumTargetLufs}, {MaximumTargetLufs}] LUFS");
    }

    /// <summary>Check the supported true-peak range.</summary>
    private static void ValidatePeak(double value, string name)
    {
        if (!double.IsFinite(value) || value < MinimumTruePeakDbfs || value > MaximumTruePeakDbfs)
            throw new ArgumentOutOfRangeException(name, $"True peak must be [{MinimumTruePeakDbfs}, {MaximumTruePeakDbfs}] dBFS");
    }
}
